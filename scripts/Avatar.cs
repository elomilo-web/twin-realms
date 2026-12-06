using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// A character built from the Quaternius universal rig (data/avatar.json): a plain base body (male or female, skin coloured
/// by race), hair, and every equipped piece as a separate asset bound to the same skeleton, so gear moves with the body.
/// Weapons and shields are separate models held in the hand bones; items without a model yet fall back to procedural shapes.
/// Trinkets are never shown. Animations come from the Universal Animation Libraries, merged once per body.
/// The model faces -Z like the rest of the game.
/// </summary>
public partial class Avatar : Node3D
{
    // ------------------------------------------------------------------ data
    static JsonDocument? _doc;
    static JsonElement Cfg { get { _doc ??= JsonUtil.Load("res://data/avatar.json"); return _doc.RootElement; } }
    /// <summary>World Lab: read data/avatar.json again (avatars built after this use it; the old document is left to the collector, not disposed,
    /// since elements of it may still be in use).</summary>
    public static void ResetCfg() { _doc = null; _kkTop.Clear(); }
    static string S(JsonElement e, string k, string d = "") => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? d : d;
    static List<string> L(JsonElement e, string k) { var l = new List<string>(); if (e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array) foreach (var x in v.EnumerateArray()) l.Add(x.GetString() ?? ""); return l; }
    const string OutfitDir = "res://assets/models/outfit/", HairDir = "res://assets/models/hair/", WeaponDir = "res://assets/models/weapons/";

    public Node3D Body = null!; public bool Female; public Appearance Look = new();
    Skeleton3D _sk = null!; AnimationPlayer _ap = null!; string _sex = "male", _libKey = "male";   // _libKey: the clip library (and measured strides) of this body
    readonly Dictionary<string, List<Node>> _slot = new();
    readonly Dictionary<string, BoneAttachment3D> _att = new();
    readonly List<Node> _hair = new();
    public Node3D? BladeBase, BladeTip; public bool HasModel;

    /// <summary>Hair models of a body, in the order of data/avatar.json hair.male / hair.female (the creator's hair styles index into this).</summary>
    public static List<string> HairFiles(bool female) => Cfg.TryGetProperty("hair", out var h) ? L(h, female ? "female" : "male") : new List<string>();

    static bool? _ok;
    /// <summary>True when the character models are installed (otherwise callers keep their procedural bodies).</summary>
    public static bool Available => _ok ??= ResourceLoader.Exists(S(Cfg.GetProperty("bodies"), "male"));

    // ------------------------------------------------------------------ body
    public void Build(Appearance ap, string seed)
    {
        Look = ap; Female = ap.Female; _sex = Female ? "female" : "male"; _libKey = _sex;
        int sh = 17; foreach (char ch in seed) sh = unchecked(sh * 31 + ch);   // string.GetHashCode is randomised per run in .NET: the style changed every launch
        TStart();
        if (BuildKay(ap, sh))
        {   // KayKit body (AvatarKay.cs): no realistic skin, eyes, hair, race pieces or creator proportions (they are fitted to the realistic body)
            // the clips' tracks are "Armature/Skeleton3D:<bone>"; the chibi models' armature node is KC_Rig_<name>: without this rename
            // no track resolves and the body stands frozen in its rest pose (arms straight out) whatever plays
            if (_sk.GetParent() is Node arm && arm != Body && arm.GetParent() == Body && arm.Name != "Armature") arm.Name = "Armature";
            if (Body.GetPathTo(_sk).ToString() != "Armature/Skeleton3D") GD.PrintErr("[AVATAR] skeleton at " + Body.GetPathTo(_sk) + ": the clips will not reach it");
            _ap = new AnimationPlayer { Name = "Anim" }; Body.AddChild(_ap); _ap.RootNode = new NodePath("..");
            _ap.AddAnimationLibrary("", Library(_libKey, _sk));
            TMark("clips");
            HasModel = true; Play("idle"); CharRim.Apply(this); ApplyHeadLayer(); AddClock();
            TMark("rim+idle"); TEnd("build", KayModel);
            return;
        }
        var ps = GD.Load<PackedScene>(S(Cfg.GetProperty("bodies"), _sex));
        Body = ps.Instantiate<Node3D>(); Body.Name = "Body"; AddChild(Body);
        Body.Rotation = new Vector3(0, Mathf.Pi, 0);   // glTF faces +Z, the game faces -Z
        Body.Scale = new Vector3(ap.Bulk, ap.Height, ap.Bulk);
        _sk = (Skeleton3D)Body.FindChild("Skeleton3D", true, false)!;
        if (_sk.FindBone("Head") >= 0) _sk.AddChild(new HeadLook { Name = "HeadLook", Av = this });   // head turns toward the target + leans into turns
        foreach (var c in _sk.GetChildren())
            if (c is MeshInstance3D mi)
            {
                mi.LodBias = 4f;   // the body's auto-LOD would open seams against the garments as the camera distance changes
                if (mi.Name.ToString().Contains("Eye") && !mi.Name.ToString().Contains("brow"))
                {
                    _eyeMi = mi; _eyeFull = mi.Mesh as ArrayMesh;
                    if (ap.IrisTint && IrisEyes(mi, ap)) continue;   // F-36: a chosen eye colour recolours the iris only (AvatarFace.cs)
                    if (ap.GlowEyes) Tint(mi, null, ap.Eyes, 2.5f); continue;
                }
                if (mi.Name.ToString().Contains("brow")) { Tint(mi, null, ap.Hair.Darkened(.2f), 0, true, 0, Genshin.Kind.Hair); continue; }
                if (RealSkin(mi, ap.Skin, SkinTexture(_sex))) continue;   // gothic realism body (tools/blender_gothic/humans.py): textured skin (A-34: MakeHuman face skin, AvatarHead.cs)
                Tint(mi, null, ap.Skin, 0, true, 0, Genshin.Kind.Skin);   // flat skin colour reads best under the toon shader and follows the race
            }
        // hair, picked from the list by the seed so a hero always keeps the same style
        var hl = L(Cfg.GetProperty("hair"), _sex); if (hl.Count > 0)
        {
            int h = ap.HairStyle >= 0 ? ap.HairStyle : (int)((uint)sh % (uint)hl.Count);   // F-36: the style chosen in the creator; past the list = bald
            string Ext(string n) => n.EndsWith(".glb") || n.EndsWith(".gltf") ? n : n + ".gltf";   // TR_* hair is .glb
            if (h < hl.Count) _hair.AddRange(HairPiece(Ext(hl[h]), ap.Hair));   // A-34: MakeHuman hair on the Head bone (AvatarHead.cs)
            string beard = S(Cfg.GetProperty("hair"), "beard");
            if (ap.Beard && !Female && beard != "") _hair.AddRange(AddPart(HairDir + Ext(beard), "hair", ap.Hair, true));
        }
        if (Cfg.TryGetProperty("raceFeatures", out var rf) && rf.ValueKind == JsonValueKind.True) RaceFeatures(ap);   // ears, horns, tusks, tails, wings (F-35)
        // race head size (F-35) and the creator's proportions (F-36: head shape, shoulders, legs), all on bones after the animation
        if ((Mathf.Abs(ap.HeadScale - 1f) > .005f || !ap.HeadShape.IsEqualApprox(Vector3.One) || Mathf.Abs(ap.Shoulders - 1f) > .002f || Mathf.Abs(ap.Legs - 1f) > .002f) && _sk.FindBone("Head") >= 0)
            _sk.AddChild(new BodyShape { Name = "BodyShape", Head = ap.HeadScale, HeadShape = ap.HeadShape, Shoulders = ap.Shoulders, Legs = ap.Legs });
        _ap = new AnimationPlayer { Name = "Anim" }; Body.AddChild(_ap); _ap.RootNode = new NodePath("..");
        _ap.AddAnimationLibrary("", Library(_sex, _sk));
        HasModel = true; Play("idle"); CharRim.Apply(this); ApplyHeadLayer(); AddClock();   // AvClock: the attack time warp and hit pauses (AvatarMotion.cs)
        TMark("realistic body"); TEnd("build", _sex);
    }

    /// <summary>
    /// Realistic body skin (material TR_Skin with a baked detail texture): the race colour multiplies the texture, and the
    /// skin gets subsurface scattering. False when the mesh is not such a body (the toon path then paints it flat).
    /// </summary>
    static bool RealSkin(MeshInstance3D mi, Color skin, Texture2D? tex = null)
    {
        if (mi.Mesh == null) return false;
        bool any = false;
        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
        {
            if (mi.Mesh.SurfaceGetMaterial(s) is not StandardMaterial3D b || b.AlbedoTexture == null || !(b.ResourceName ?? "").StartsWith("TR_Skin")) continue;
            var sm = MatCache.Variant(b, "skin|" + MatCache.Hex(skin) + "|" + (tex?.GetInstanceId() ?? 0), d =>   // shared per (body, skin colour, texture)
            {
                if (tex != null) d.AlbedoTexture = tex;   // A-34: data/avatar.json skinTexture (same UV map: the MakeHuman default)
                // the race colour MULTIPLIES the baked skin texture (never replaces it); no lightening, which read pale and pink
                d.AlbedoColor = new Color(skin.R, skin.G, skin.B, 1f);
                // less scatter and a rougher surface than the json values: strong SSS + low roughness read as wax
                d.SubsurfScatterEnabled = true; d.SubsurfScatterStrength = Mathf.Min(JsonUtil.F(Cfg, "skinScatter", .35f) * .7f, .28f); d.SubsurfScatterSkinMode = true;
                d.Roughness = Mathf.Clamp(JsonUtil.F(Cfg, "skinRoughness", .55f) + .08f, .6f, .72f);
                d.MetallicSpecular = .35f;   // skin F0 is low (~0.028): a softer sheen than the 0.5 default
                d.RimEnabled = true; d.Rim = .22f; d.RimTint = .55f;   // faint skin-tinted rim so the face is not flat against the light
            });
            mi.SetSurfaceOverrideMaterial(s, sm); any = true;
        }
        return any;
    }

    /// <summary>Realistic hair (material TR_Hair, strand atlas with alpha): the hair colour multiplies the strands; alpha cut, two-sided.</summary>
    static bool RealHair(MeshInstance3D mi, Color? tint)
    {
        if (mi.Mesh == null) return false;
        bool any = false;
        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
        {
            if (mi.Mesh.SurfaceGetMaterial(s) is not StandardMaterial3D b || !(b.ResourceName ?? "").StartsWith("TR_Hair")) continue;
            var hm = MatCache.Variant(b, "hair|" + (tint is { } ht ? MatCache.Hex(ht) : "-"), d =>   // shared per (hair, colour)
            {
                if (tint != null) d.AlbedoColor = tint.Value.Lightened(.1f);
                d.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor; d.AlphaScissorThreshold = .42f;
                d.AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverage;
                d.CullMode = BaseMaterial3D.CullModeEnum.Disabled; d.Roughness = JsonUtil.F(Cfg, "hairRoughness", .7f);
                d.SpecularMode = BaseMaterial3D.SpecularModeEnum.SchlickGgx;
            });
            mi.SetSurfaceOverrideMaterial(s, hm); mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.On; any = true;
        }
        // F-04: the CharRim overlay has no alpha test, so on strand cards it drew every WHOLE card additively: at grazing angles
        // (the camera turning round the hero) the hair washed out grey-white. Cards keep only their own alpha-cut material.
        if (any) mi.SetMeta("norim", true);
        return any;
    }

    /// <summary>Copies a material and recolours it. flat = drop the texture and use the colour as is. grow pushes clothing out along its normals so the body never shows through.</summary>
    static void Tint(MeshInstance3D mi, Color? mul, Color? set, float glow = 0, bool flat = false, float grow = 0, Genshin.Kind kind = Genshin.Kind.Cloth, bool vertexColor = false)
    {
        for (int s = 0; s < (mi.Mesh?.GetSurfaceCount() ?? 0); s++)
        {
            if (mi.GetActiveMaterial(s) is not BaseMaterial3D b) continue;
            var src = GothicMats.For(b.ResourceName);   // realistic shared material for G_* names (tools/blender_gothic)
            bool noVc = mi.Mesh is ArrayMesh am0 && (am0.SurfaceGetFormat(s) & Mesh.ArrayFormat.FormatColor) == 0;
            // shared (MatCache): one result per source material and every input below, for every avatar wearing it (was a copy per surface per avatar)
            string key = "avt|" + b.GetInstanceId() + "|" + (mul is { } mk ? MatCache.Hex(mk) : "-") + "|" + (set is { } sk ? MatCache.Hex(sk) : "-") + "|" + glow.ToString("0.###")
                         + "|" + (flat ? 1 : 0) + "|" + grow.ToString("0.#####") + "|" + (int)kind + "|" + (vertexColor ? 1 : 0) + "|" + (src != null && mi.Skin != null ? 1 : 0) + "|" + (noVc ? 1 : 0);
            mi.SetSurfaceOverrideMaterial(s, MatCache.Get(key, () => TintMake(mi, s, b, src, mul, set, glow, flat, grow, kind, vertexColor)));
        }
    }
    static Material TintMake(MeshInstance3D mi, int s, BaseMaterial3D b, BaseMaterial3D? src, Color? mul, Color? set, float glow, bool flat, float grow, Genshin.Kind kind, bool vertexColor)
    {
        {
            var d = (BaseMaterial3D)(src ?? b).Duplicate();
            if (src != null && mi.Skin != null)
            {   // worn (skinned) gear: triplanar would slide over animated cloth, so use the body UVs (garments are lifted off the body)
                d.Uv1Triplanar = false; float k = JsonUtil.F(Cfg, "clothUvScale", 6f); d.Uv1Scale = new Vector3(k, k, 1);
            }
            if (vertexColor) d.VertexColorUseAsAlbedo = true;   // kit pieces are coloured per vertex only
            else if (d.VertexColorUseAsAlbedo && mi.Mesh is ArrayMesh am && (am.SurfaceGetFormat(s) & Mesh.ArrayFormat.FormatColor) == 0)
                d.VertexColorUseAsAlbedo = false;   // garments without vertex colours: never let a missing colour stream darken the material
            bool metal = d.Metallic >= .5f;
            if (flat && set != null) { d.AlbedoTexture = null; d.AlbedoColor = set.Value; }
            else if (set != null) d.AlbedoColor = set.Value;
            // cloth tints recolour fabric and leather only: metal keeps its steel grey (a multiply turned plate into black rubber)
            if (mul != null && !metal) d.AlbedoColor = d.AlbedoColor * mul.Value;
            if (src != null && mi.Skin != null && !metal && d.NormalTexture != null)
            {   // worn cloth/leather: keep the weave readable up close (normal map on, a touch stronger; slight sheen instead of dead-flat)
                d.NormalEnabled = true; d.NormalScale = Mathf.Max(d.NormalScale, 1.25f); d.Roughness = Mathf.Min(d.Roughness, .92f);
            }
            if (glow > 0) { d.EmissionEnabled = true; d.Emission = set ?? d.AlbedoColor; d.EmissionEnergyMultiplier = glow; }
            if (src == null) d.NormalEnabled = false;   // the toon look does not use normal maps (the gothic materials keep theirs)
            if (grow > 0) { d.Grow = true; d.GrowAmount = grow; }
            Toon.Apply(d); return Genshin.From(d, kind);   // characters get the Genshin-style shader (Genshin.cs)
        }
    }

    /// <summary>Loads an outfit/hair glTF and moves its skinned meshes onto our skeleton (bound by bone name).</summary>
    List<Node> AddPart(string path, string slot, Color? tint = null, bool flat = false)
    {
        var res = new List<Node>();
        if (!ResourceLoader.Exists(path)) { GD.PrintErr("[AVATAR] missing part " + path); return res; }
        var inst = GD.Load<PackedScene>(path).Instantiate<Node3D>();
        var psk = (Skeleton3D?)inst.FindChild("Skeleton3D", true, false);
        if (_sk == null) { GD.PrintErr("[AVATAR] AddPart before Build: " + path); inst.QueueFree(); return res; }
        if (psk != null)
            foreach (var c in psk.GetChildren())
            {
                if (c is not MeshInstance3D mi) continue;
                var skin = mi.Skin?.Duplicate() as Skin;
                if (skin != null)
                    for (int i = 0; i < skin.GetBindCount(); i++)
                    {
                        string bn = skin.GetBindName(i)?.ToString() ?? ""; int bb = skin.GetBindBone(i);
                        if (bn == "" && bb >= 0 && bb < psk.GetBoneCount()) skin.SetBindName(i, psk.GetBoneName(bb));   // bind by name, not index
                    }
                psk.RemoveChild(mi); mi.Owner = null; _sk.AddChild(mi); mi.Skeleton = new NodePath(".."); mi.Skin = skin;
                mi.LodBias = slot == "hair" ? 128f : 4f;   // F-04: imported auto-LODs collapse flat strand cards and thin cloth shells as the camera moves; always full detail up close
                float grow = slot == "hair" ? 0f : .006f;
                var kind = slot == "hair" ? Genshin.Kind.Hair : Genshin.Kind.Cloth;
                if (RealHair(mi, tint)) { res.Add(mi); continue; }   // gothic realism strand cards (tools/blender_gothic/humans.py)
                if (tint != null) Tint(mi, flat ? null : tint, flat ? tint : null, 0, flat, grow, kind); else Tint(mi, null, null, 0, false, grow, kind);
                res.Add(mi);
            }
        inst.QueueFree();
        if (!_slot.TryGetValue(slot, out var l)) _slot[slot] = l = new List<Node>(); l.AddRange(res);
        return res;
    }

    void Clear(string slot) { if (_slot.TryGetValue(slot, out var l)) { foreach (var n in l) if (IsInstanceValid(n)) { n.GetParent()?.RemoveChild(n); n.QueueFree(); } l.Clear(); } }

    BoneAttachment3D Att(string bone)
    {
        if (_sk == null) throw new InvalidOperationException("Avatar.Build must run before gear is added");
        if (_att.TryGetValue(bone, out var a)) return a;
        a = new BoneAttachment3D { Name = "At_" + bone, BoneName = bone }; _sk.AddChild(a); _att[bone] = a; return a;
    }
    /// <summary>A holder on a bone whose axes match the model (Y up, +Z forward in glTF space) at rest, offset in model space.</summary>
    Node3D Holder(string bone, Vector3 posModel, Vector3 rotDeg, string slot)
    {
        var at = Att(bone);
        var h = new Node3D { Name = "Hold_" + slot, Transform = HoldXf(_sk, bone, posModel, rotDeg) };
        // KayKit body: held items keep their real size (kaykit.weaponScale x), not the model's scale to kaykit.height
        if (IsKay && slot is "weapon" or "shield" or "tool" or "held") h.Scale = Vector3.One * (KF("weaponScale", 1f) / _kkScale);
        h.SetMeta("bone", bone); at.AddChild(h);
        if (!_slot.TryGetValue(slot, out var l)) _slot[slot] = l = new List<Node>(); l.Add(h);
        return h;
    }
    /// <summary>The holder's transform relative to its bone for a position and rotation given in model space at rest (see data/avatar.json "hold").</summary>
    public static Transform3D HoldXf(Skeleton3D sk, string bone, Vector3 posModel, Vector3 rotDeg)
    {
        int bi = sk.FindBone(bone);
        return HoldXf(bi >= 0 ? sk.GetBoneGlobalRest(bi).Basis.Orthonormalized() : Basis.Identity, posModel, rotDeg);
    }
    /// <summary>Same, from the bone's rest basis (skeleton space, orthonormalized).</summary>
    public static Transform3D HoldXf(Basis rest, Vector3 posModel, Vector3 rotDeg)
    {
        var want = Basis.FromEuler(rotDeg * (Mathf.Pi / 180f));
        return new Transform3D(rest.Inverse() * want, rest.Inverse() * posModel);
    }

    // ------------------------------------------------------------------ for test bots (FitBot)
    public Skeleton3D? Skel => _sk;
    /// <summary>World position of a hand (where spells and shots leave from), or null before the body is built.</summary>
    public Vector3? HandPos(bool left)
    {
        if (_sk == null) return null; int b = _sk.FindBone(left ? "hand_l" : "hand_r"); if (b < 0) return null;
        return _sk.GlobalTransform * _sk.GetBoneGlobalPose(b).Origin;
    }
    /// <summary>The base body mesh (set once the avatar has been dressed).</summary>
    public MeshInstance3D? BodyMesh => _bodyMi;
    public IReadOnlyList<Node> SlotNodes(string slot) => _slot.TryGetValue(slot, out var l) ? l : Array.Empty<Node>();
    public float ClipLength(string clip) => _ap != null && _ap.HasAnimation(clip) ? (float)_ap.GetAnimation(clip).Length : 0f;
    /// <summary>Holds an action's clip still at a fraction of its length (0..1), so a pose can be measured or photographed.</summary>
    public void PoseAt(string key, float frac, int step = 0)
    {
        if (_ap == null) return; string n = Clip(key, step); if (!_ap.HasAnimation(n)) n = Clip("idle");
        if (!_ap.HasAnimation(n)) return;
        _ap.Play(n, 0); _ap.Seek(_ap.GetAnimation(n).Length * Mathf.Clamp(frac, 0, 1), true); _ap.Pause(); Cur = n;
    }

    /// <summary>
    /// Rigid Twin Realms kit pieces (assets/models/kit/&lt;model&gt;.glb) on bones, from a gear rule's "kit" list:
    /// { "model": "armor/helm_knight", "bone": "Head", "pos": [x,y,z], "rot": [deg], "scale": s or [x,y,z] }. pos/rot are in model space at rest, like "hold".
    /// </summary>
    List<Node> KitPieces(JsonElement rule, string slot)
    {
        var made = new List<Node>();
        if (!rule.TryGetProperty("kit", out var list) || list.ValueKind != JsonValueKind.Array) return made;
        foreach (var k in list.EnumerateArray())
        {
            string path = "res://assets/models/kit/" + S(k, "model") + ".glb", bone = S(k, "bone", "Head");
            if (!ResourceLoader.Exists(path)) { GD.PrintErr("[AVATAR] missing kit piece " + path); continue; }
            if (_sk.FindBone(bone) < 0) { GD.PrintErr("[AVATAR] no bone " + bone + " for " + path); continue; }
            var h = Holder(bone, V(k, "pos", Vector3.Zero), V(k, "rot", Vector3.Zero), slot);
            var sc = k.TryGetProperty("scale", out var sv) && sv.ValueKind == JsonValueKind.Number ? Vector3.One * sv.GetSingle() : V(k, "scale", Vector3.One);
            var inst = GD.Load<PackedScene>(path).Instantiate<Node3D>(); inst.Scale = sc; h.AddChild(inst);
            foreach (var n in inst.FindChildren("*", "MeshInstance3D", true, false)) if (n is MeshInstance3D mi) Tint(mi, null, null, vertexColor: true);
            made.Add(h);
        }
        return made;
    }
    static Vector3 V(JsonElement e, string k, Vector3 d) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array ? new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) : d;

    // ------------------------------------------------------------------ hide the body under clothes
    // The free outfits were made for a slimmer body than the free base body, so skin would poke through tight clothes.
    // After dressing, body triangles that lie under any clothing vertex are removed (cached per outfit), like most games do.
    MeshInstance3D? _bodyMi; ArrayMesh? _bodyFull;
    static readonly Dictionary<string, ArrayMesh> _masked = new();
    void MaskBody()
    {
        if (_bodyMi == null) foreach (var c in _sk.GetChildren()) if (c is MeshInstance3D mi && !_slotHas(mi) && !mi.Name.ToString().Contains("Eye") && !mi.Name.ToString().Contains("brow")) { _bodyMi = mi; _bodyFull = mi.Mesh as ArrayMesh; break; }
        if (_bodyMi == null || _bodyFull == null) return;
        // cloth vertices bucketed in 3 cm cells; a body vertex is "under cloth" if a cloth vertex is within R of it.
        // The head slot is left out: hoods are loose, and their face opening would otherwise cut into the face.
        // F-03: skin near a garment OPENING (collar, sleeve ends, leg holes, glove cuffs, boot tops) is always kept. Cutting it
        // left a ragged hole R wide past the hem, so the inside of the shirt showed as a dark band at the neck, shoulders and hips
        // and the head and limbs looked detached from the body. Openings = boundary edges of the welded cloth mesh.
        const float R = .045f, E = .055f; var grid = new Dictionary<Vector3I, List<Vector3>>(); var edge = new Dictionary<Vector3I, List<Vector3>>(); var key = new System.Text.StringBuilder(_sex);
        void Put(Dictionary<Vector3I, List<Vector3>> g, Vector3 v, float r) { var c = Cell(v, r); if (!g.TryGetValue(c, out var cl)) g[c] = cl = new List<Vector3>(); cl.Add(v); }
        var cloth = new List<MeshInstance3D>();
        foreach (var slot in new[] { "armor", "hands", "feet" })
            if (_slot.TryGetValue(slot, out var l))
                foreach (var n in l) if (n is MeshInstance3D mi && mi.Mesh != null && mi.Skin != null) { cloth.Add(mi); key.Append('|').Append(mi.Mesh.ResourcePath).Append(mi.Name); }
        if (!_masked.ContainsKey(key.ToString()))   // cloth grids are only needed to build a new masked body
                foreach (var mi in cloth)
                    {
                        var edges = new Dictionary<(Vector3I, Vector3I), int>(); var at = new Dictionary<Vector3I, Vector3>();
                        Vector3I Q(Vector3 v) { var q = new Vector3I(Mathf.RoundToInt(v.X * 1000), Mathf.RoundToInt(v.Y * 1000), Mathf.RoundToInt(v.Z * 1000)); at[q] = v; return q; }   // welded at 1 mm (UV seams split vertices)
                        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                        {
                            var sa = mi.Mesh.SurfaceGetArrays(s); var cv = (Vector3[])sa[(int)Mesh.ArrayType.Vertex];
                            foreach (var v in cv) Put(grid, v, R);
                            var ci = sa[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? Enumerable.Range(0, cv.Length).ToArray() : (int[])sa[(int)Mesh.ArrayType.Index];
                            for (int t = 0; t + 2 < ci.Length; t += 3)
                                for (int e = 0; e < 3; e++)
                                {
                                    var a = Q(cv[ci[t + e]]); var b = Q(cv[ci[t + (e + 1) % 3]]); if (a == b) continue;
                                    var ek = a.X < b.X || a.X == b.X && (a.Y < b.Y || a.Y == b.Y && a.Z < b.Z) ? (a, b) : (b, a);
                                    edges[ek] = edges.GetValueOrDefault(ek) + 1;
                                }
                        }
                        foreach (var (ek, cnt) in edges) if (cnt == 1) { Put(edge, at[ek.Item1], E); Put(edge, at[ek.Item2], E); }
                    }
        bool Near(Dictionary<Vector3I, List<Vector3>> g, Vector3 p, float r)
        {
            var c = Cell(p, r);
            for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                        if (g.TryGetValue(c + new Vector3I(x, y, z), out var cl)) foreach (var q in cl) if (q.DistanceSquaredTo(p) < r * r) return true;
            return false;
        }
        // ...and a body vertex only counts as covered when cloth lies OVER it (along its normal), not merely beside it: past a hem
        // the nearest cloth vertex sits sideways along the skin. (Garment shells with a closed rim have no open edges at all.)
        const float T = .02f;
        bool Over(Vector3 p, Vector3 nrm)
        {
            var c = Cell(p, R);
            for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                        if (grid.TryGetValue(c + new Vector3I(x, y, z), out var cl))
                            foreach (var q in cl)
                            {
                                var d = q - p; if (d.LengthSquared() >= R * R) continue;
                                float along = d.Dot(nrm); if (along < -.01f) continue;   // cloth must be outside the skin
                                if ((d - nrm * along).LengthSquared() < T * T) return true;
                            }
            return false;
        }
        bool Under(Vector3 p, Vector3 nrm) => (nrm == Vector3.Zero ? Near(grid, p, R) : Over(p, nrm)) && !Near(edge, p, E);
        string k = key.ToString(); int nb = _sk.FindBone("neck_01");
        float neckY = nb >= 0 ? _sk.GetBoneGlobalRest(nb).Origin.Y + .02f : 1.5f;
        float neckX = nb >= 0 ? _sk.GetBoneGlobalRest(nb).Origin.X : 0f, neckZ = nb >= 0 ? _sk.GetBoneGlobalRest(nb).Origin.Z : 0f;
        if (!_masked.TryGetValue(k, out var masked))
        {
            masked = new ArrayMesh();
            for (int bs = 0; bs < _bodyFull.GetBlendShapeCount(); bs++) masked.AddBlendShape(_bodyFull.GetBlendShapeName(bs));
            masked.BlendShapeMode = _bodyFull.BlendShapeMode;
            for (int s = 0; s < _bodyFull.GetSurfaceCount(); s++)
            {
                var arr = _bodyFull.SurfaceGetArrays(s); var verts = (Vector3[])arr[(int)Mesh.ArrayType.Vertex]; var idx = (int[])arr[(int)Mesh.ArrayType.Index];
                bool[] under = new bool[verts.Length];
                var nrms = arr[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.Nil ? null : (Vector3[])arr[(int)Mesh.ArrayType.Normal];
                // the neck column down to the collarbones always stays: a collar never sits tight enough to hide it fully, and
                // a hole there shows the inside of the shirt as a dark band (the head looked cut off from the body)
                bool NeckCol(Vector3 p) => p.Y > neckY - .11f && new Vector2(p.X - neckX, p.Z - neckZ).Length() < .085f;
                for (int i = 0; i < verts.Length; i++) under[i] = verts[i].Y < neckY && !NeckCol(verts[i]) && Under(verts[i], nrms != null && i < nrms.Length ? nrms[i].Normalized() : Vector3.Zero);   // never cut the face (collars and scarves sit close to the chin)
                var keep = new List<int>(idx.Length);
                for (int t = 0; t + 2 < idx.Length; t += 3) if (!(under[idx[t]] && under[idx[t + 1]] && under[idx[t + 2]])) { keep.Add(idx[t]); keep.Add(idx[t + 1]); keep.Add(idx[t + 2]); }
                arr[(int)Mesh.ArrayType.Index] = keep.ToArray();
                for (int ci = (int)Mesh.ArrayType.Custom0; ci <= (int)Mesh.ArrayType.Custom3; ci++) arr[ci] = new Variant();   // unused extra channels; re-adding them needs their packed format
                var flags = _bodyFull.SurfaceGetFormat(s) & Mesh.ArrayFormat.FlagUse8BoneWeights;   // keep 8-bone skinning if the body uses it
                masked.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr, _bodyFull.SurfaceGetBlendShapeArrays(s), null, flags);
                masked.SurfaceSetMaterial(s, _bodyFull.SurfaceGetMaterial(s));
            }
            _masked[k] = masked;
        }
        _bodyMi.Mesh = FaceMesh(EarMesh(masked));   // A-34: race ears (AvatarHead.cs), then F-36: the creator's face sculpt and markings on top (AvatarFace.cs); the plain mesh when there are none
    }
    static Vector3I Cell(Vector3 v, float r) => new(Mathf.FloorToInt(v.X / r), Mathf.FloorToInt(v.Y / r), Mathf.FloorToInt(v.Z / r));
    bool _slotHas(Node n) { foreach (var l in _slot.Values) if (l.Contains(n)) return true; return false; }

    // ------------------------------------------------------------------ back accessories
    /// <summary>Swaps the hairstyle for a given hair file in assets/models/hair (bosses and story characters with a fixed look).</summary>
    public void SetHair(string file, Color colour)
    {
        if (IsKay) return;   // KayKit heads carry their own hair; realistic hair would float on the chibi head
        foreach (var n in _hair) if (IsInstanceValid(n)) { n.GetParent()?.RemoveChild(n); n.QueueFree(); }
        _hair.Clear(); if (_slot.TryGetValue("hair", out var l)) l.Clear();
        _hair.AddRange(HairPiece(file, colour));
    }

    public Node3D? Cape;
    /// <summary>A plain cloth cape on the upper back: the fallback when an equipped cape has no kit model. Rotate Cape about X to let it stream back.</summary>
    public void AddCape(Color c)
    {
        var hold = Cfg.GetProperty("hold").GetProperty("cape");
        var h = Holder("spine_03", V(hold, "pos", new Vector3(0, .12f, -.14f)), V(hold, "rot", Vector3.Zero), "cape");
        Cape = new Node3D { Name = "Cape" }; h.AddChild(Cape);
        var mat = MatCache.Get("av.cape|" + MatCache.Hex(c), () => new StandardMaterial3D { AlbedoColor = c, CullMode = BaseMaterial3D.CullModeEnum.Disabled, Roughness = .9f });
        Cape.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.44f, .95f, .02f) }, MaterialOverride = mat, Position = new Vector3(0, -.47f, 0) });
    }

    /// <summary>Feathered wings on the upper back (Golden Wings, Scarletta's single angel wing). Each wing is a pivot that FlapWings moves.</summary>
    public Node3D? WingL, WingR;
    readonly List<(MeshInstance3D mi, int surf, Material mat)> _feathers = new();
    /// <summary>Puts the plain feather material back on the wing cards after the gear glow (GearFx) added its full-quad pass.</summary>
    void RestoreFeathers() { foreach (var (mi, s, m) in _feathers) if (IsInstanceValid(mi)) { mi.SetSurfaceOverrideMaterial(s, m); mi.MaterialOverlay = null; } }
    public void AddWings(Color feather, Color edge, bool left = true, bool right = true, float span = 1f, float glow = .5f)
    {
        if (IsKay && KayWings(feather, edge, left, right, span, glow)) return;   // chibi bodies: the toy wing (AvatarKay.cs, KC_Wing.glb)
        // where the wings sit on the back (x = to each side): a KayKit body's back is further out (data/avatar.json kaykit.wings)
        var wp = IsKay ? KV("wings", "pos", new Vector3(.1f, .15f, -.42f)) : new Vector3(.08f, .1f, -.17f);
        if (IsKay && KayCfg is { } kc && kc.TryGetProperty("wings", out var kw)) span *= JsonUtil.F(kw, "span", 1f);
        // gothic realism: a real feathered wing (tools/blender_gothic/armor.py wing_angel), mirrored for the other side
        string wingPath = S(Cfg, "wingModel", "res://assets/models/kit/armor/wing_angel.glb");
        if (ResourceLoader.Exists(wingPath) && ResourceLoader.Exists("res://assets/textures/gothic/feather.png"))
        {
            string wk = MatCache.Hex(feather) + "|" + MatCache.Hex(edge) + "|" + glow.ToString("0.###");   // shared per (feather, edge, glow)
            var fm = MatCache.Get("av.feather|" + wk, () => new StandardMaterial3D
            {
                AlbedoTexture = GD.Load<Texture2D>("res://assets/textures/gothic/feather.png"), AlbedoColor = feather, Roughness = .6f,
                Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor, AlphaScissorThreshold = .4f, CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverage, BacklightEnabled = true, Backlight = feather * .35f,
                EmissionEnabled = glow > 0, Emission = feather, EmissionEnergyMultiplier = glow * .4f, VertexColorUseAsAlbedo = true,
            });
            var am = MatCache.Get("av.featherEdge|" + MatCache.Hex(edge), () => new StandardMaterial3D { AlbedoColor = edge, Metallic = .7f, Roughness = .35f, VertexColorUseAsAlbedo = true });
            foreach (float s in new[] { 1f, -1f })
            {
                if (s > 0 && !left || s < 0 && !right) continue;
                var h = Holder("spine_03", new Vector3(s * wp.X, wp.Y, wp.Z), Vector3.Zero, "cape");
                var pivot = new Node3D { Name = s > 0 ? "WingL" : "WingR" }; h.AddChild(pivot);
                if (s > 0) WingL = pivot; else WingR = pivot;
                var w = GD.Load<PackedScene>(wingPath).Instantiate<Node3D>(); w.Scale = new Vector3(s * span, span, span); pivot.AddChild(w);
                foreach (var n in w.FindChildren("*", "MeshInstance3D", true, false))
                    if (n is MeshInstance3D mi && mi.Mesh != null)
                        for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++)
                        {
                            bool fe = (mi.Mesh.SurfaceGetMaterial(i)?.ResourceName ?? "").StartsWith("TR_Feather");
                            mi.SetSurfaceOverrideMaterial(i, fe ? fm : am);
                            // feather cards are alpha-cut quads: the rim overlay and the gear-glow pass have no alpha test and draw the
                            // WHOLE quad (white rectangles at grazing angles in flight), so the cards keep only their own material
                            if (fe) { mi.SetMeta("norim", true); _feathers.Add((mi, i, fm)); }
                        }
            }
            FlapWings(0, false);
            return;
        }
        string bk = MatCache.Hex(feather) + "|" + MatCache.Hex(edge) + "|" + glow.ToString("0.###");   // shared per (feather, edge, glow)
        var mat = MatCache.Get("av.wing|" + bk, () => new StandardMaterial3D { AlbedoColor = feather, Metallic = .55f, Roughness = .35f, CullMode = BaseMaterial3D.CullModeEnum.Disabled, EmissionEnabled = glow > 0, Emission = feather, EmissionEnergyMultiplier = glow });
        var tip = MatCache.Get("av.wingTip|" + bk, () => new StandardMaterial3D { AlbedoColor = edge, Metallic = .8f, Roughness = .25f, CullMode = BaseMaterial3D.CullModeEnum.Disabled, EmissionEnabled = true, Emission = edge, EmissionEnergyMultiplier = glow + .3f });
        foreach (float s in new[] { 1f, -1f })
        {
            if (s > 0 && !left || s < 0 && !right) continue;
            var h = Holder("spine_03", new Vector3(s * wp.X, wp.Y, wp.Z), Vector3.Zero, "cape");
            var pivot = new Node3D { Name = s > 0 ? "WingL" : "WingR" }; h.AddChild(pivot);
            if (s > 0) WingL = pivot; else WingR = pivot;
            // the arm of the wing: rises outward, then the feathers fan down from it
            float arm = .62f * span, rise = Mathf.DegToRad(32);
            var armDir = new Vector3(s * Mathf.Cos(rise), Mathf.Sin(rise), -.15f).Normalized();
            pivot.AddChild(new MeshInstance3D { Mesh = new CapsuleMesh { Radius = .035f * span, Height = arm, RadialSegments = 8, Rings = 2 }, MaterialOverride = tip, Position = armDir * arm / 2, Rotation = new Vector3(0, 0, -s * (Mathf.Pi / 2 - rise)) });
            for (int i = 0; i < 9; i++)
            {
                float t = .2f + .8f * i / 8f; var root = armDir * arm * t;
                float ang = Mathf.DegToRad(Mathf.Lerp(-118, -28, i / 8f)), len = (.38f + .62f * Mathf.Sin(Mathf.Pi * (.15f + .7f * i / 8f))) * span;   // longest near the tip
                var dir = new Vector3(s * Mathf.Cos(ang) * .35f + s * .2f * t, Mathf.Sin(ang), -.08f).Normalized();
                // the feather's long side (local Y) runs along dir, its flat face toward the back (Z)
                var zAx = new Vector3(0, 0, 1); var xAx = dir.Cross(zAx).Normalized(); zAx = xAx.Cross(dir).Normalized();
                var f = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.11f * span, len, .018f) }, MaterialOverride = i >= 7 ? tip : mat, Position = root + dir * len / 2 + new Vector3(0, 0, -.012f * i) };
                f.Basis = new Basis(xAx, dir, zAx); pivot.AddChild(f);
                // a shorter covert feather over each primary
                var c = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.1f * span, len * .45f, .02f) }, MaterialOverride = mat, Position = root + dir * len * .22f + new Vector3(0, 0, .015f) };
                c.Basis = f.Basis; pivot.AddChild(c);
            }
        }
        FlapWings(0, false);
    }
    /// <summary>Wings beat while flying and fold back along the body otherwise.</summary>
    public void FlapWings(float t, bool flying)
    {
        if (KayFlap(t, flying)) return;   // the chibi toy wings fold and beat their own way (AvatarKay.cs)
        foreach (var (w, s) in new[] { (WingL, 1f), (WingR, -1f) })
        {
            if (w == null || !IsInstanceValid(w)) continue;
            // in flight: spread, swept back and tilted so the fan of feathers reads from behind and from the side (an unswept flat
            // wing is a single line side-on); the beat lifts and drops the whole wing about the shoulder
            w.Rotation = flying ? new Vector3(-.28f, -s * .55f, s * (.12f + Mathf.Sin(t * 7f) * .45f)) :new Vector3(.15f, -s * .9f, -s * .25f + s * Mathf.Sin(t * 1.3f) * .03f);
        }
    }
    /// <summary>
    /// Local hero only (first person, CameraRig): head-region pieces (hair, beard, eyes, brows, helm, race features) draw on
    /// CameraRig.HeadLayer alone, which the first-person camera culls; every other camera and the lights still see them (shadows stay).
    /// Re-applied after Build / Dress / SetHair, since those make new meshes.
    /// </summary>
    public bool OwnHeadLayer { get => _ownHead; set { _ownHead = value; ApplyHeadLayer(); } }
    bool _ownHead;
    void ApplyHeadLayer()
    {
        if (!_ownHead || _sk == null) return;
        static void L(Node n) { if (n is VisualInstance3D v) v.Layers = CameraRig.HeadLayer; foreach (var c in n.GetChildren()) L(c); }
        foreach (var h in _hair) if (IsInstanceValid(h)) L(h);
        foreach (var mi in _kkHead) if (IsInstanceValid(mi)) mi.Layers = CameraRig.HeadLayer;   // KayKit head, hood, helmet, hat
        foreach (var c in _sk.GetChildren())
            if (c is MeshInstance3D mi) { var nm = mi.Name.ToString(); if (nm.Contains("Eye") || nm.Contains("brow") || nm.Contains("Teeth") || nm.Contains("Tongue") || nm.Contains("lash")) mi.Layers = CameraRig.HeadLayer; }
        foreach (var s in new[] { "head", "race", "racetop" }) foreach (var n in SlotNodes(s)) if (IsInstanceValid(n)) L(n);
    }
    /// <summary>Shows the hair even under gear that would hide it (bosses who wear a helm-less plate but keep their hair).</summary>
    public void ShowHair() { foreach (var h in _hair) if (h is Node3D h3 && IsInstanceValid(h3)) h3.Visible = true; }
    /// <summary>A holder on a bone for a custom piece (bosses' own weapons and ornaments), placed in model space at rest like "hold".</summary>
    public Node3D Socket(string bone, Vector3 pos, Vector3 rotDeg, string slot = "extra") => Holder(bone, pos, rotDeg, slot);
    /// <summary>The right-hand holder a held weapon of this type would use: +Z runs along the blade from the grip.</summary>
    public Node3D HandSocket(string wt = "sword") { var (hp, hr) = WeaponHold(wt, ""); if (IsKay) hp += KV("holdNudge", "right", Vector3.Zero); return Holder("hand_r", hp, hr, "held"); }

    // ------------------------------------------------------------------ race features (F-35)
    // Small anime-style attachments on bones, fitted to the skull measured for the helmets (data/avatar.json head _help). Head bone
    // frame, model space (+Y up, +Z = the face): skull top +0.148, eyes +0.035, half width 0.084, face 0.11 in front, back 0.09 behind.
    // Ears and tusks: slot "race"; fox ears and horns: "racetop" (hidden under helmets and hoods with the hair); tails and wings: "racebody".
    static StandardMaterial3D RMat(Color c, float rough = .7f, float alpha = 1f, float glow = 0f)
        => MatCache.Get("av.race|" + MatCache.Hex(c) + "|" + rough.ToString("0.###") + "|" + alpha.ToString("0.###") + "|" + glow.ToString("0.###"), () =>   // shared (MatCache)
        {
            var m = new StandardMaterial3D { AlbedoColor = c with { A = alpha }, Roughness = rough };
            if (alpha < 1f) { m.Transparency = BaseMaterial3D.TransparencyEnum.Alpha; m.CullMode = BaseMaterial3D.CullModeEnum.Disabled; }
            if (glow > 0f) { m.EmissionEnabled = true; m.Emission = c; m.EmissionEnergyMultiplier = glow; }
            return m;
        });
    static Mesh Cone(float len, float r0, float r1, int seg = 8) => new CylinderMesh { Height = len, BottomRadius = r0, TopRadius = r1, RadialSegments = seg, Rings = 1 };
    static readonly SphereMesh UnitBall = new() { Radius = .5f, Height = 1f, RadialSegments = 14, Rings = 7 };
    /// <summary>A mesh (built along +Y, centred) laid from <paramref name="at"/> along <paramref name="dir"/> for len metres; scale = (wide, along, thin) on its own axes, thin = thinAxis.</summary>
    static MeshInstance3D Piece(Node3D parent, Mesh mesh, Material mat, Vector3 at, Vector3 dir, Vector3 thinAxis, float len, Vector3 scale, bool shadow = true)
    {
        var y = dir.Normalized(); var z = thinAxis - y * thinAxis.Dot(y);
        z = z.LengthSquared() < 1e-6f ? (Mathf.Abs(y.Z) < .9f ? Vector3.Back : Vector3.Right) : z.Normalized();
        var x = y.Cross(z);
        var mi = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, CastShadow = shadow ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off };
        mi.Transform = new Transform3D(new Basis(x * scale.X, y * scale.Y, z * scale.Z), at + y * len * .5f);
        parent.AddChild(mi); return mi;
    }
    /// <summary>A tapered horn or tail segment; returns its tip.</summary>
    static Vector3 Seg(Node3D p, Material m, Vector3 at, Vector3 dir, float len, float r0, float r1, int seg = 8)
    {
        Piece(p, Cone(len, r0, r1, seg), m, at, dir, Vector3.Back, len, Vector3.One); return at + dir.Normalized() * len;
    }

    void RaceFeatures(Appearance ap)
    {
        string ears = ap.Ears != "" ? ap.Ears : ap.PointyEars ? "pointy" : "", horns = ap.HornKind != "" ? ap.HornKind : ap.Horns ? "curl" : "";
        var skin = RMat(ap.Skin); var bone = RMat(new Color(.9f, .85f, .72f), .45f);
        bool head = _sk.FindBone("Head") >= 0;
        // A-34: a kind with a MakeHuman ear shape (data/avatar.json earMorphs) reshapes the body's own ears (EarMesh, AvatarHead.cs);
        // the procedural pieces below stay for kinds without one (or a body without ear data)
        bool morph = EarRecipe(ears, out _); _earKind = morph ? ears : "";
        if (head && (ears != "" && !morph || ap.Tusks))
        {
            var h = Holder("Head", Vector3.Zero, Vector3.Zero, "race");
            var fin = RMat(ap.Skin.Lerp(new Color(.2f, .75f, .8f), .45f), .4f, .9f);
            foreach (float s in new[] { -1f, 1f })
            {
                if (morph) { }
                else if (ears == "pointy")   // elf / fae: a flat blade sweeping back and up from the side of the head
                    Piece(h, Cone(.078f, .026f, .002f, 8), skin, new Vector3(s * .074f, .022f, -.012f), new Vector3(s * .62f, .42f, -.66f), new Vector3(s * .7f, 0, .7f), .078f, new Vector3(1, 1, .36f));
                else if (ears == "fin")   // tidekin: a webbed fin behind the jaw
                {
                    Piece(h, Cone(.09f, .036f, .002f, 3), fin, new Vector3(s * .076f, .018f, -.006f), new Vector3(s * .42f, .32f, -.85f), new Vector3(s, 0, 0), .09f, new Vector3(1, 1, .22f));
                    Piece(h, Cone(.06f, .024f, .002f, 3), fin, new Vector3(s * .078f, -.012f, -.004f), new Vector3(s * .4f, -.1f, -.9f), new Vector3(s, 0, 0), .06f, new Vector3(1, 1, .22f));
                }
                if (ap.Tusks) Piece(h, Cone(.032f, .009f, .001f, 6), bone, new Vector3(s * .024f, -.052f, .086f), new Vector3(s * .15f, 1f, .2f), Vector3.Back, .032f, Vector3.One);
            }
        }
        if (head && (ears == "fox" && !morph || horns != ""))
        {
            var t = Holder("Head", Vector3.Zero, Vector3.Zero, "racetop");
            var fur = RMat(ap.Hair, .85f); var inner = RMat(ap.Hair.Lerp(new Color(1f, .9f, .85f), .65f), .9f);
            var horn = horns == "oni" ? RMat(new Color(.95f, .88f, .62f), .4f) : horns == "dragon" ? RMat(ap.Skin.Darkened(.55f), .35f) : RMat(new Color(.2f, .17f, .24f), .35f);
            foreach (float s in new[] { -1f, 1f })
            {
                if (ears == "fox" && !morph)   // beastkin: tall triangular ears standing out of the hair
                {
                    Piece(t, Cone(.105f, .046f, .003f, 4), fur, new Vector3(s * .05f, .132f, -.014f), new Vector3(s * .32f, 1f, -.1f), Vector3.Back, .105f, new Vector3(1, 1, .4f));
                    Piece(t, Cone(.075f, .03f, .002f, 4), inner, new Vector3(s * .051f, .136f, -.004f), new Vector3(s * .32f, 1f, -.1f), Vector3.Back, .075f, new Vector3(1, 1, .3f));
                }
                switch (horns)
                {
                    case "curl":   // shadowkin: ram-like horns curling back over the ears
                    {
                        var p = Seg(t, horn, new Vector3(s * .045f, .124f, .045f), new Vector3(s * .3f, .85f, -.35f), .06f, .022f, .016f);
                        p = Seg(t, horn, p, new Vector3(s * .35f, .2f, -.9f), .06f, .016f, .009f);
                        Seg(t, horn, p, new Vector3(s * .1f, -.6f, -.6f), .045f, .009f, .001f); break;
                    }
                    case "dragon":   // drakeling: long horns swept straight back
                    {
                        var p = Seg(t, horn, new Vector3(s * .04f, .128f, .035f), new Vector3(s * .2f, .6f, -.75f), .085f, .024f, .016f);
                        p = Seg(t, horn, p, new Vector3(s * .12f, .25f, -1f), .085f, .016f, .006f);
                        Seg(t, horn, p, new Vector3(0, .35f, -1f), .05f, .006f, .001f); break;
                    }
                    case "oni":   // oni: short ivory horns from the brow
                    {
                        var p = Seg(t, horn, new Vector3(s * .038f, .13f, .06f), new Vector3(s * .25f, 1f, .2f), .06f, .02f, .011f);
                        Seg(t, horn, p, new Vector3(s * .1f, 1f, -.1f), .035f, .011f, .001f); break;
                    }
                }
            }
        }
        if (ap.Tail != "" && _sk.FindBone("pelvis") >= 0)
        {
            var b = Holder("pelvis", Vector3.Zero, Vector3.Zero, "racebody"); var root = new Vector3(0, .04f, -.1f);
            if (ap.Tail == "fox")   // a big fluffy tail with a pale tip
            {
                var fur = RMat(ap.Hair, .9f); var p = root;
                foreach (var (d, len, r) in new[] { (new Vector3(0, -.35f, -1f), .16f, .06f), (new Vector3(0, .35f, -1f), .16f, .075f), (new Vector3(0, .9f, -.5f), .14f, .068f) })
                { Piece(b, UnitBall, fur, p, d, Vector3.Right, len, new Vector3(r * 2f, len * 1.5f, r * 2f)); p += d.Normalized() * len; }
                Piece(b, UnitBall, RMat(new Color(.96f, .94f, .9f), .9f), p - new Vector3(0, .9f, -.5f).Normalized() * .03f, new Vector3(0, .9f, -.5f), Vector3.Right, .09f, new Vector3(.1f, .12f, .1f));
            }
            else   // dragon: a scaled tail tapering to the ground behind
            {
                var sc = RMat(ap.Skin.Darkened(.2f), .45f); var p = root;
                p = Seg(b, sc, p, new Vector3(0, -.4f, -1f), .2f, .055f, .04f, 10);
                p = Seg(b, sc, p, new Vector3(0, -.75f, -.65f), .2f, .04f, .024f, 10);
                Seg(b, sc, p, new Vector3(0, -.35f, -1f), .18f, .024f, .002f, 10);
            }
        }
        if (ap.Wings == "fae" && _sk.FindBone("spine_03") >= 0)
        {   // fae: two pairs of thin glowing dragonfly wings on the upper back
            var b = Holder("spine_03", Vector3.Zero, Vector3.Zero, "racebody");
            var wm = RMat(new Color(.72f, .93f, 1f), .2f, .42f, .6f);
            foreach (float s in new[] { -1f, 1f })
            {
                var root = new Vector3(s * .035f, .06f, -.13f);
                Piece(b, UnitBall, wm, root, new Vector3(s * .85f, .62f, -.35f), Vector3.Back, .42f, new Vector3(.17f, .42f, .008f), false);
                Piece(b, UnitBall, wm, root - new Vector3(0, .03f, 0), new Vector3(s * .82f, -.45f, -.3f), Vector3.Back, .3f, new Vector3(.12f, .3f, .008f), false);
            }
        }
    }

    // ------------------------------------------------------------------ gear
    /// <summary>Finds the gear rule for an item name (first rule whose keyword occurs in the name; "" matches anything).</summary>
    static JsonElement? Rule(string slot, string name)
    {
        if (!Cfg.TryGetProperty(slot, out var list) || list.ValueKind != JsonValueKind.Array) return null;
        foreach (var r in list.EnumerateArray()) foreach (var k in L(r, "match")) if (k == "" || name.Contains(k)) return r;
        return null;
    }
    string Part(string p)
    {
        var name = p.Replace("{s}", Female ? "Female" : "Male");
        if (Cfg.TryGetProperty("partAlias", out var al) && al.TryGetProperty(name, out var a)) name = a.GetString() ?? name;
        return OutfitDir + name + (name.EndsWith(".glb") ? "" : ".gltf");   // TR_* gothic garments are .glb
    }
    Color? TintOf(JsonElement r, Color classTint)
    {
        var t = S(r, "tint"); if (t == "") return null; if (t == "class") return classTint.Lightened(.25f); return Color.FromHtml(t);
    }

    /// <summary>Dresses the body from equipped items (null = nothing in that slot). classTint colours robes; outfitTint (enemies, NPCs) colours everything.</summary>
    public void Dress(Func<string, Item?> eq, string wt, Color classTint, Color? outfitTint = null)
    {
        TStart();
        foreach (var s in new[] { "armor", "head", "hands", "feet", "weapon", "shield", "cape" }) Clear(s);
        BladeBase = BladeTip = null; OffGrip = null; Cape = null; WingL = WingR = null; _feathers.Clear();
        TMark("clear");
        if (IsKay) DressKay(eq);   // KayKit body: its own helmet / hat / cape parts, no garments (AvatarKay.cs)
        else DressBody(eq, classTint, outfitTint);
        TMark("worn");
        HoldGear(eq, wt);
        TMark("held");
        TEnd("dress", IsKay ? KayModel : _sex);
    }

    // ---- build timing (the creator preview's hitch, 2026-12-06): the parts of a Build / Dress, printed for the first of each body
    // model and for any that takes over avatarTimeMs (data/perf.json, default 25 ms): "[AVATAR] build kc_knight 41.2 ms (body 12.0, ...)"
    static readonly HashSet<string> _timedOnce = new();
    System.Diagnostics.Stopwatch? _tw; List<string>? _tParts; long _tLast;
    void TStart() { _tw = System.Diagnostics.Stopwatch.StartNew(); _tParts = new List<string>(8); _tLast = 0; }
    void TMark(string part)
    {
        if (_tw == null || _tParts == null) return;
        long now = _tw.ElapsedTicks; _tParts.Add($"{part} {(now - _tLast) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0}"); _tLast = now;
    }
    void TEnd(string what, string key)
    {
        if (_tw == null || _tParts == null) return;
        double ms = _tw.Elapsed.TotalMilliseconds; _tw = null;
        if (_timedOnce.Add(what + "|" + key) || ms > PerfCfg.F("avatarTimeMs", 25f)) GD.Print($"[AVATAR] {what} {key} {ms:0.0} ms ({string.Join(", ", _tParts)})");
        _tParts = null;
    }

    void DressBody(Func<string, Item?> eq, Color classTint, Color? outfitTint)
    {
        bool hideHair = false;
        // cape: an equipment slot (none when nothing is equipped)
        var cp = eq("cape");
        if (cp != null && Rule("cape", cp.Name) is { } cr)
        {
            var kit = KitPieces(cr, "cape");
            if (kit.Count > 0 && kit[0] is Node3D ch && ch.GetChildCount() > 0) Cape = ch.GetChild<Node3D>(0);   // the piece itself swings about its top (Player)
            else if (S(cr, "proc") == "wings" || cp.Wings) { var (wf, we) = TwinRealms.Wings.Colors(cp); AddWings(wf, we); }   // Golden Wings, or a raid boss's wings in their colours
            else if (S(cr, "proc") == "cape") AddCape(GearFx.ColorOf(cp));
            foreach (var n in SlotNodes("cape")) if (n is Node3D n3) GearFx.Apply(n3, cp, false);
            RestoreFeathers();
        }
        foreach (var slot in new[] { "armor", "hands", "feet", "head" })
        {
            var it = eq(slot); List<string> parts; Color? tint = null; string proc = ""; JsonElement? rule = null;
            if (it == null) { parts = L(Cfg.GetProperty("default"), slot); tint = outfitTint; }
            else
            {
                var r = Rule(slot, it.Name); if (r == null) continue; rule = r;
                parts = L(r.Value, "parts"); proc = S(r.Value, "proc");
                var ruleTint = TintOf(r.Value, classTint);
                tint = ruleTint != null && outfitTint != null ? ruleTint.Value.Lerp(outfitTint.Value, .5f) : ruleTint ?? outfitTint;
                if (r.Value.TryGetProperty("hideHair", out var hh) && hh.ValueKind == JsonValueKind.True) hideHair = true;
            }
            // tints multiply textured cloth, so they are softened toward white to recolour without going muddy or black
            Color? soft = tint?.Lerp(Colors.White, .35f);
            // metal hands/feet (Gauntlets, Greaves, Sabatons): the rule's optional "material" ("iron", "steel", "brass" or a G_ name)
            // replaces the glove/boot shell's leather with real metal; without the key, metal item names still get iron
            string metalMat = rule != null ? S(rule.Value, "material") : "";
            if (metalMat == "" && it != null && (slot == "hands" || slot == "feet") && MetalWords.Any(w => it.Name.Contains(w))) metalMat = "iron";
            if (metalMat != "") soft = null;   // no cloth tint on metal
            var made = new List<Node>(); foreach (var p in parts) made.AddRange(AddPart(Part(p), slot, soft));
            if (metalMat != "") foreach (var n in made) if (n is MeshInstance3D pm) Metalize(pm, metalMat);
            var kit = rule != null ? KitPieces(rule.Value, slot) : new List<Node>(); made.AddRange(kit);
            if (proc != "" && kit.Count == 0) made.Add(Helmet(proc, it!));   // the procedural shape only when no kit piece loaded
            if (it != null) foreach (var n in made) if (n is Node3D n3) GearFx.Apply(n3, it, false);
        }
        foreach (var h in _hair) if (h is Node3D h3) h3.Visible = !hideHair;
        foreach (var n in SlotNodes("racetop")) if (n is Node3D r3 && IsInstanceValid(r3)) r3.Visible = !hideHair;   // fox ears and horns go under helmets and hoods
        _earsHidden = hideHair;   // A-34: shaped ears shrink to their earMorphs "helm" share under helmets and hoods (EarMesh)
        MaskBody();
    }

    void HoldGear(Func<string, Item?> eq, string wt)
    {
        // weapon and shield
        var w = eq("weapon"); var wcfg = Cfg.GetProperty("weapons");
        bool twoHanded = Weapons.Get(wt).Hands > 1 || Weapons.Get(wt).LeftHand;
        var sh = eq("shield"); OffBase = OffTip = null;
        // A-12 dual wield: a weapon in the shield slot is held in the left hand; the main weapon then always sits in the right
        bool offWeapon = sh != null && !twoHanded && sh.Slot == "weapon" && sh.Wt != null && w != null;
        if (wcfg.TryGetProperty(wt, out var wc)) HoldWeapon(wt, wc, w, offWeapon ? 1 : 0);
        if (offWeapon) { if (wcfg.TryGetProperty(sh!.Wt!, out var oc)) HoldWeapon(sh.Wt!, oc, sh, 2); }
        else if (sh != null && !twoHanded && sh.Slot != "weapon") HoldShield(sh);
        BowGear();   // a held bow: its bending string and the bow pose / carry (AvatarBow.cs)
        CharRim.Apply(this); ApplyHeadLayer();
    }

    static readonly string[] MetalWords = { "Gauntlet", "Greave", "Sabaton", "Plated" };   // not Vambrace: Bracers/Vambraces = leather gloves + the iron Vambraces garment

    /// <summary>Puts a shared gothic metal (avatar.json gear rule "material") on every surface of a worn, skinned part.</summary>
    static void Metalize(MeshInstance3D mi, string material)
    {
        string g = material.StartsWith("G_") ? material : "G_Metal_" + char.ToUpperInvariant(material[0]) + material[1..].ToLowerInvariant();
        var src = GothicMats.For(g) ?? GothicMats.For("G_Metal_Iron");
        if (src == null || mi.Mesh == null) return;
        float k = JsonUtil.F(Cfg, "clothUvScale", 6f) * .5f;   // plates: broader texture than the cloth weave
        // one shared result per metal (MatCache): it was a copy per surface per worn piece
        var mm = MatCache.Get("av.metal|" + src.GetInstanceId() + "|" + k.ToString("0.###"), () =>
        {
            var d = (BaseMaterial3D)src.Duplicate();
            d.Uv1Triplanar = false; d.Uv1Scale = new Vector3(k, k, 1);   // body UVs: triplanar would slide over the animated mesh
            d.VertexColorUseAsAlbedo = false;   // glove/boot shells carry no vertex colours
            d.Grow = true; d.GrowAmount = .006f;
            Toon.Apply(d); return Genshin.From(d, Genshin.Kind.Cloth);
        });
        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++) mi.SetSurfaceOverrideMaterial(s, mm);
    }

    /// <summary>The off-hand weapon's trail marks when dual wielding (A-12); null otherwise.</summary>
    public Node3D? OffBase, OffTip;
    /// <summary>Where the free hand holds the main weapon (behind the fist on the handle; Weapons.BuildKit), null for none. HeroPose.TwoHands.</summary>
    public Node3D? OffGrip;
    /// <param name="hand">0 = the type's own hand (data/avatar.json); 1 = forced into the right hand (main weapon while dual wielding);
    /// 2 = the off-hand weapon: left hand, in the "shield" slot nodes, its marks in OffBase / OffTip.</param>
    void HoldWeapon(string wt, JsonElement wc, Item? it, int hand = 0)
    {
        bool cfgLeft = S(wc, "hand") == "left", left = hand == 2 || (hand == 0 && cfgLeft); var hold = Cfg.GetProperty("hold").GetProperty(left ? "left" : "right");
        var (hp, hr) = WeaponHold(wt, Weapons.KitModelFor(wt, it).Model);
        if (left != cfgLeft)
        {   // the other hand than the type was fitted for: that hand's own position, the type's rotation mirrored (x, -y, 180 - z)
            hp = V(hold, "pos", Vector3.Zero); var r0 = wc.TryGetProperty("rot", out _) ? V(wc, "rot", Vector3.Zero) : V(Cfg.GetProperty("hold").GetProperty(cfgLeft ? "left" : "right"), "rot", Vector3.Zero);
            hr = new Vector3(r0.X, -r0.Y, 180f - r0.Z);
        }
        if (IsKay) hp += KV("holdNudge", left ? "left" : "right", Vector3.Zero);   // KayKit fists are bigger (data/avatar.json kaykit.holdNudge)
        var h = Holder(left ? "hand_l" : "hand_r", hp, hr, hand == 2 ? "shield" : "weapon");
        if (wc.TryGetProperty("proc", out _))
        {
            // no model yet: the procedural weapon, turned to point along +Z like the models
            var turn = new Node3D { Rotation = new Vector3(0, Mathf.Pi, 0) }; h.AddChild(turn);
            var (b, t) = Weapons.Build(turn, wt, it); if (hand == 2) { OffBase = b; OffTip = t; } else { BladeBase = b; BladeTip = t; OffGrip = left ? null : turn.GetNodeOrNull<Node3D>("OffGrip"); }
            GearFx.Apply(turn, it, true, 0, .9f); return;
        }
        if (hand == 2) return;   // (only the built models are fitted for the off hand)
        string model = S(wc, "model"); if (it != null && Cfg.TryGetProperty("weaponNames", out var wn)) foreach (var p in wn.EnumerateObject()) if (it.Name.Contains(p.Name)) { model = p.Value.GetString() ?? model; break; }
        float len = JsonUtil.F(wc, "len", 1f), grip = JsonUtil.F(wc, "grip", 0f);
        var inst = LoadModel(WeaponDir + model + ".fbx", len); if (inst == null) return;
        inst.Position = new Vector3(0, 0, -grip * len); h.AddChild(inst);
        BladeBase = new Node3D { Position = new Vector3(0, 0, len * (.25f - grip)) }; BladeTip = new Node3D { Position = new Vector3(0, 0, len * (1 - grip)) };
        h.AddChild(BladeBase); h.AddChild(BladeTip);
        GearFx.Apply(h, it, true, -grip * len, len);
    }

    /// <summary>
    /// Where a weapon sits in the hand (model space at rest): data/avatar.json hold.right/left, the type's "rot", and a per-model
    /// override in weapons.&lt;type&gt;.models.&lt;kit model&gt; { pos, rot } (orbs and tomes need a different grip than wands).
    /// </summary>
    public static (Vector3 pos, Vector3 rot) WeaponHold(string wt, string model)
    {
        var w = Cfg.GetProperty("weapons"); if (!w.TryGetProperty(wt, out var wc)) return (Vector3.Zero, Vector3.Zero);
        var hold = Cfg.GetProperty("hold").GetProperty(S(wc, "hand") == "left" ? "left" : "right");
        var pos = V(hold, "pos", Vector3.Zero); var rot = V(wc, "rot", V(hold, "rot", Vector3.Zero));
        if (model != "" && wc.TryGetProperty("models", out var ms) && ms.TryGetProperty(model, out var m)) { pos = V(m, "pos", pos); rot = V(m, "rot", rot); }
        return (pos, rot);
    }

    string? _tool;
    /// <summary>A held item shown when ShowTool gets no build tool ("code:rod" while fishing, Fishing.cs); null: none.</summary>
    public string? HeldOverride;
    /// <summary>Tools built in code, by "code:..." name: the builder returns the model pointing -Z, grip at the origin.</summary>
    public static readonly Dictionary<string, Func<Node3D>> CodeTools = new();
    /// <summary>
    /// Build mode: a tool (kit model name in assets/models/kit/weapons, e.g. "pickaxe_iron") in the right hand instead of the weapon,
    /// weapon and shield hidden; null puts the weapon and shield back. Cheap to call every frame; survives a re-dress.
    /// </summary>
    public void ShowTool(string? kitModel)
    {
        if (string.IsNullOrEmpty(kitModel)) kitModel = HeldOverride;   // no build tool: a held item (the fishing rod) if any
        bool on = !string.IsNullOrEmpty(kitModel);
        var have = SlotNodes("tool");
        bool valid = have.Count > 0 && have.All(n => IsInstanceValid(n));
        if (!on) { if (_tool != null) { Clear("tool"); _tool = null; } }
        else if (_tool != kitModel || !valid)
        {
            Clear("tool"); _tool = kitModel;
            var (hp, hr) = WeaponHold("axe", "");
            if (IsKay) hp += KV("holdNudge", "right", Vector3.Zero);
            var h = Holder("hand_r", hp, hr, "tool");
            var turn = new Node3D { Rotation = new Vector3(0, Mathf.Pi, 0) }; h.AddChild(turn);   // kit models point -Z after BuildKit; the hold wants +Z
            bool built;
            if (kitModel!.StartsWith("code:")) { built = CodeTools.TryGetValue(kitModel, out var mk); if (built) turn.AddChild(mk!()); }   // a tool built in code (Fishing.cs rod)
            else built = Weapons.BuildTool(turn, kitModel!);
            if (!built) { Clear("tool"); _tool = null; }
        }
        foreach (var s in new[] { "weapon", "shield" }) foreach (var n in SlotNodes(s)) if (n is Node3D n3 && IsInstanceValid(n3)) n3.Visible = !on || _tool == null;
    }

    void HoldShield(Item it)
    {
        string model = "Shield_Round"; if (Cfg.TryGetProperty("shields", out var sm)) foreach (var p in sm.EnumerateObject()) if (p.Name == "" || it.Name.Contains(p.Name)) { model = p.Value.GetString() ?? model; if (p.Name != "") break; }
        var hold = Cfg.GetProperty("hold").GetProperty("shield");
        var h = Holder("lowerarm_l", V(hold, "pos", Vector3.Zero) + (IsKay ? KV("holdNudge", "shield", Vector3.Zero) : Vector3.Zero), V(hold, "rot", Vector3.Zero), "shield");
        // gothic kit shields (assets/models/kit/weapons, avatar.json "kitShields") win over the Quaternius ones; same facing (+Z, upright)
        string kit = ""; if (Cfg.TryGetProperty("kitShields", out var km)) foreach (var p in km.EnumerateObject()) if (p.Name == "" || it.Name.Contains(p.Name)) { kit = p.Value.GetString() ?? kit; if (p.Name != "") break; }
        string kitPath = "res://assets/models/kit/weapons/" + kit + ".glb", kk = KayKitWeapons.ShieldPath(it.Name, kit); if (kk != "") kitPath = kk;   // KayKit shield (weapons.json kaykit.shields)
        bool useKit = (kit != "" || kk != "") && ResourceLoader.Exists(kitPath);
        float shSize = JsonUtil.F(Cfg, "shieldSize", .62f);   // A-35: greatshields (and doors) are drawn taller (avatar.json kitShieldSize)
        if (useKit && Cfg.TryGetProperty("kitShieldSize", out var kss)) foreach (var p in kss.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number && it.Name.Contains(p.Name)) { shSize = p.Value.GetSingle(); break; }
        var inst = LoadModel(useKit ? kitPath : WeaponDir + model + ".fbx", shSize, true); if (inst == null) return;
        if (useKit) foreach (var n in inst.FindChildren("*", "MeshInstance3D", true, false)) if (n is MeshInstance3D mi) Tint(mi, null, null, vertexColor: kk == "");   // KayKit: textured, no vertex colours
        h.AddChild(inst); GearFx.Apply(h, it, false);
    }

    /// <summary>Loads a prop model inside a pivot. Weapons: the long axis is turned to point along +Z from the grip (the model's origin)
    /// and scaled to size metres, whatever axis/units the file used. longest = just scale the largest side to size (shields).</summary>
    static Node3D? LoadModel(string path, float size, bool longest = false)
    {
        if (!ResourceLoader.Exists(path)) { GD.PrintErr("[AVATAR] missing model " + path); return null; }
        var inst = GD.Load<PackedScene>(path).Instantiate<Node3D>();
        var box = new Aabb(); bool any = false;
        void Walk(Node n, Transform3D t)
        {
            if (n is MeshInstance3D mi && mi.Mesh != null) { var ab = t * mi.GetAabb(); box = any ? box.Merge(ab) : ab; any = true; }
            foreach (var c in n.GetChildren()) Walk(c, c is Node3D n3 ? t * n3.Transform : t);
        }
        Walk(inst, inst.Transform);   // includes the importer's unit scale and axis turn (FBX meshes come in at x100, Z-up)
        var pivot = new Node3D { Name = "Model" }; pivot.AddChild(inst);
        if (!any) return pivot;
        var sz = box.Size;
        if (longest) { pivot.Scale = Vector3.One * (size / Mathf.Max(sz.X, Mathf.Max(sz.Y, sz.Z))); return pivot; }
        int ax = sz.X >= sz.Y && sz.X >= sz.Z ? 0 : sz.Y >= sz.Z ? 1 : 2;
        float lo = box.Position[ax], hi = box.End[ax]; bool neg = -lo > hi; float len = Mathf.Max(Mathf.Abs(lo), Mathf.Abs(hi));
        var b = ax == 2 ? Basis.Identity : ax == 1 ? new Basis(Vector3.Right, Mathf.Pi / 2) : new Basis(Vector3.Up, -Mathf.Pi / 2);   // long axis -> +Z
        if (neg) b = new Basis(Vector3.Up, Mathf.Pi) * b;
        pivot.Transform = new Transform3D(b.Scaled(Vector3.One * (size / Mathf.Max(.0001f, len))), Vector3.Zero);
        return pivot;
    }

    /// <summary>Helmets without a model yet: simple shapes on the head, coloured like the item.</summary>
    Node3D Helmet(string kind, Item it)
    {
        var h = Holder("Head", new Vector3(0, .1f, .01f), Vector3.Zero, "head");
        var steel = MatCache.Get("av.helm.steel", () => new StandardMaterial3D { AlbedoColor = new Color(.75f, .78f, .84f), Metallic = .6f, Roughness = .4f });   // shared (MatCache)
        var gold = MatCache.Get("av.helm.gold", () => new StandardMaterial3D { AlbedoColor = new Color(.9f, .72f, .32f), Metallic = .7f, Roughness = .35f });
        var leather = MatCache.Get("av.helm.leather", () => new StandardMaterial3D { AlbedoColor = new Color(.42f, .28f, .16f) });
        var slit = MatCache.Get("av.helm.slit", () => new StandardMaterial3D { AlbedoColor = new Color(.05f, .05f, .06f) });
        var gc = GearFx.ColorOf(it); var gem = MatCache.Get("av.helm.gem|" + MatCache.Hex(gc), () => new StandardMaterial3D { AlbedoColor = gc, EmissionEnabled = true, Emission = gc, EmissionEnergyMultiplier = 1.5f });
        void P(Mesh m, Material mt, Vector3 pos, Vector3? rot = null) => h.AddChild(new MeshInstance3D { Mesh = m, MaterialOverride = mt, Position = pos, Rotation = rot ?? Vector3.Zero });
        switch (kind)
        {
            case "greathelm": P(new CylinderMesh { TopRadius = .135f, BottomRadius = .14f, Height = .25f, RadialSegments = 14 }, steel, new Vector3(0, .0f, 0)); P(new SphereMesh { Radius = .136f, Height = .14f, IsHemisphere = true, RadialSegments = 14, Rings = 4 }, steel, new Vector3(0, .12f, 0)); P(new BoxMesh { Size = new Vector3(.17f, .018f, .02f) }, slit, new Vector3(0, .02f, .135f)); break;
            case "helm": P(new SphereMesh { Radius = .128f, Height = .19f, IsHemisphere = true, RadialSegments = 14, Rings = 5 }, steel, new Vector3(0, .02f, -.005f)); P(new CylinderMesh { TopRadius = .13f, BottomRadius = .13f, Height = .03f, RadialSegments = 14 }, gold, new Vector3(0, .02f, -.005f)); P(new BoxMesh { Size = new Vector3(.022f, .09f, .015f) }, steel, new Vector3(0, -.03f, .128f)); break;
            case "cap": P(new SphereMesh { Radius = .122f, Height = .14f, IsHemisphere = true, RadialSegments = 12, Rings = 4 }, leather, new Vector3(0, .04f, -.01f)); break;
            default: P(new TorusMesh { InnerRadius = .108f, OuterRadius = .118f, Rings = 18, RingSegments = 4 }, gold, new Vector3(0, .04f, 0), new Vector3(-.12f, 0, 0)); P(new SphereMesh { Radius = .016f, Height = .032f }, gem, new Vector3(0, .055f, .115f)); break;
        }
        return h;
    }

    // ------------------------------------------------------------------ animation
    static readonly Dictionary<string, AnimationLibrary> _libs = new();
    const string Baked = "res://assets/models/anim/clips.res";
    /// <summary>Tools (--measure-attacks): load every clip of the source libraries instead of the small baked set.</summary>
    public static bool UseSources;
    /// <summary>Every clip name this body can play.</summary>
    public IEnumerable<string> ClipNames => _ap == null ? Array.Empty<string>() : _ap.GetAnimationList().Select(n => n.ToString());
    /// <summary>The clips for one body. Uses the small baked library (only the clips the game plays) and scales the pelvis
    /// height to this body; without it, merges the full source libraries (slow, and they are not exported).</summary>
    static AnimationLibrary Library(string key, Skeleton3D target)
    {
        if (_libs.TryGetValue(key, out var lib)) return lib;
        // the library (clips scaled to the pelvis height, the sliced attacks) and the measured strides depend only on the skeleton's rest
        // pose: the chibi class models all share the game's one rig, so a model with the same rest pose as one built before takes its
        // library and strides as they are (each new class in the creator rebuilt them: duplicating and resampling every clip)
        string sig = SkelSig(target);
        if (_libBySig.TryGetValue(sig, out var k0) && _libs.TryGetValue(k0, out var shared))
        {
            _libs[key] = shared; if (_strides.TryGetValue(k0, out var st)) _strides[key] = st;
            return shared;
        }
        lib = LibraryBuild(key, target); _libBySig[sig] = key; return lib;
    }
    static readonly Dictionary<string, string> _libBySig = new();
    /// <summary>The skeleton's bones and rest poses (rounded to 0.1 mm / 0.0001), as one string: equal = the same clips and strides.</summary>
    static string SkelSig(Skeleton3D sk)
    {
        var sb = new System.Text.StringBuilder(sk.GetBoneCount() * 40);
        for (int i = 0; i < sk.GetBoneCount(); i++)
        {
            var r = sk.GetBoneRest(i); var q = r.Basis.GetRotationQuaternion();
            sb.Append(sk.GetBoneName(i)).Append(':').Append(sk.GetBoneParent(i)).Append(':')
              .Append(Mathf.RoundToInt(r.Origin.X * 1e4f)).Append(',').Append(Mathf.RoundToInt(r.Origin.Y * 1e4f)).Append(',').Append(Mathf.RoundToInt(r.Origin.Z * 1e4f)).Append(',')
              .Append(Mathf.RoundToInt(q.X * 1e4f)).Append(',').Append(Mathf.RoundToInt(q.Y * 1e4f)).Append(',').Append(Mathf.RoundToInt(q.Z * 1e4f)).Append(',').Append(Mathf.RoundToInt(q.W * 1e4f)).Append(';');
        }
        return sb.ToString();
    }
    static AnimationLibrary LibraryBuild(string key, Skeleton3D target)
    {
        foreach (var _ in LibrarySteps(key, target, int.MaxValue)) { }
        return _libs[key];
    }

    // ---- the first clip library built ahead, a few clips a frame (the title screen: WarmClips), so the creator's first body finds it ready
    static bool _warmStarted; static Resource? _bakedRef;   // (the clips file kept referenced so it stays cached)
    static IEnumerator<int>? _warm; static Skeleton3D? _warmSk; static Node3D? _warmBody; static string _warmSig = "", _warmKey = "";
    /// <summary>
    /// Starts building the clip library of the chibi rig in the background of the title screen: data/perf.json avatarWarmClips clips a
    /// frame (default 6) on host's process frames. Idempotent; a body built meanwhile simply builds its own (the first one done is kept).
    /// </summary>
    public static void WarmClips(Node host)
    {
        if (_warm != null || host == null || !GodotObject.IsInstanceValid(host) || !host.IsInsideTree() || !KayKit) return;
        string model = "";
        if (KayCfg is { } k && k.TryGetProperty("byClass", out var bc) && bc.ValueKind == JsonValueKind.Object)
            foreach (var p in bc.EnumerateObject()) { model = KayValue(p.Value, 0).model; if (model != "") break; }
        if (model == "" && KayCfg is { } k2) model = S(k2, "default");
        string path = model != "" ? KayPath(model) : "";
        if (path == "" || !ResourceLoader.Exists(path) || _libs.ContainsKey("kk_" + model)) return;
        // the model and the baked clips are loaded on a worker first (Ui.WarmHeroModels loads the models one at a time; the clips
        // file is asked for here): a plain load of either on the main thread would be a hitch of its own
        bool baked = !UseSources && ResourceLoader.Exists(Baked);
        if (_warmStarted) return; _warmStarted = true;
        if (baked && !ResourceLoader.HasCached(Baked)) ResourceLoader.LoadThreadedRequest(Baked);
        _warm = Enumerable.Empty<int>().GetEnumerator();   // (marks the warm-up as under way)
        var tree = host.GetTree(); long t0 = 0; int waited = 0;
        bool BakedReady() => !baked || ResourceLoader.HasCached(Baked) || ResourceLoader.LoadThreadedGetStatus(Baked) == ResourceLoader.ThreadLoadStatus.Loaded;
        void Step()
        {
            if (_warm == null) { tree.ProcessFrame -= Step; return; }
            if (_warmSk == null)
            {   // phase 1: wait (up to ~20 s) for the model (Ui.WarmHeroModels) and the clips file, then one frame to make the rig
                if ((!ResourceLoader.HasCached(path) || !BakedReady()) && ++waited < 1200) return;
                if (baked && !ResourceLoader.HasCached(Baked) && ResourceLoader.LoadThreadedGetStatus(Baked) == ResourceLoader.ThreadLoadStatus.Loaded) _bakedRef = ResourceLoader.LoadThreadedGet(Baked);
                var body = GD.Load<PackedScene>(path)?.Instantiate<Node3D>();
                if (body == null || body.FindChild("Skeleton3D", true, false) is not Skeleton3D sk) { body?.Free(); tree.ProcessFrame -= Step; _warm = null; return; }
                _warmBody = body; _warmSk = sk; _warmKey = "kk_" + model; _warmSig = SkelSig(sk);
                _warm = LibrarySteps(_warmKey, sk, Mathf.Max(1, (int)PerfCfg.F("avatarWarmClips", 6f))).GetEnumerator();
                t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                return;
            }
            if (_libBySig.ContainsKey(_warmSig)) { tree.ProcessFrame -= Step; WarmDone(); return; }   // a body built it first
            bool more; try { more = _warm.MoveNext(); } catch (Exception e) { GD.PushWarning("[AVATAR] clip warm-up: " + e.Message); more = false; }
            if (more) return;
            tree.ProcessFrame -= Step;
            if (_libs.ContainsKey(_warmKey) && !_libBySig.ContainsKey(_warmSig)) _libBySig[_warmSig] = _warmKey;
            GD.Print($"[AVATAR] clips warmed for {_warmKey} over {(System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0} ms of frames");
            WarmDone();
        }
        tree.ProcessFrame += Step;
    }
    static void WarmDone()
    {
        _warm = null; _warmSk = null;
        if (_warmBody != null && GodotObject.IsInstanceValid(_warmBody)) _warmBody.Free();
        _warmBody = null;
    }

    /// <summary>The library build in steps: yields after every perStep clips copied and after each sliced attack; the last step stores it.</summary>
    static IEnumerable<int> LibrarySteps(string key, Skeleton3D target, int perStep)
    {
        AnimationLibrary lib; int done = 0;
        int tp = target.FindBone("pelvis"); float tgt = tp >= 0 ? target.GetBoneRest(tp).Origin.Z : 1f;
        if (!UseSources && ResourceLoader.Exists(Baked) && GD.Load<AnimationLibrary>(Baked) is { } baked)
        {
            float k = tgt / JsonUtil.F(Cfg, "animPelvis", .9167f); lib = new AnimationLibrary();
            foreach (var n in baked.GetAnimationList())
            {
                var srcA = baked.GetAnimation(n); var a = (Animation)srcA.Duplicate(true);
                foreach (var m in new[] { "rm_curve", "rm_dist" }) if (srcA.HasMeta(m) && !a.HasMeta(m)) a.SetMeta(m, srcA.GetMeta(m));
                if (a.HasMeta("rm_dist")) a.SetMeta("rm_dist", (float)a.GetMeta("rm_dist").AsDouble() * k);
                for (int t = 0; t < a.GetTrackCount(); t++) if (a.TrackGetType(t) == Animation.TrackType.Position3D)
                        for (int i = 0; i < a.TrackGetKeyCount(t); i++) a.TrackSetKeyValue(t, i, (Vector3)a.TrackGetKeyValue(t, i) * k);
                lib.AddAnimation(n, a);
                if (++done % perStep == 0) yield return done;
            }
            // clips the game now plays that the baked file does not have yet: merged from the source libraries where they exist (the editor,
            // a dev build). The release build has no sources: re-bake (godot --headless --path . -- --bake-anims) so it gets them.
            var missing = WantedClips().Where(c => !lib.HasAnimation(c)).ToHashSet();
            if (missing.Count > 0)
            {
                bool src = L(Cfg, "anims").Any(s => ResourceLoader.Exists(s));
                if (src) { var extra = Merge(tgt, missing); foreach (var n in extra.GetAnimationList()) if (!lib.HasAnimation(n)) lib.AddAnimation(n, extra.GetAnimation(n)); }
                GD.Print($"[AVATAR] {missing.Count} clips not in clips.res ({string.Join(", ", missing)}): " + (src ? "merged from the source libraries; re-bake with --bake-anims" : "no source libraries here, those actions use their fallbacks; re-bake with --bake-anims"));
            }
        }
        else lib = Merge(tgt, null);
        foreach (var _ in AttackAnimSteps(lib)) if (perStep != int.MaxValue) yield return ++done;
        if (perStep != int.MaxValue) yield return ++done;
        MeasureStrides(key, lib, target);
        GD.Print($"[AVATAR] {key}: {lib.GetAnimationList().Count} clips");
        _libs[key] = lib;
    }

    /// <summary>--list-anims: prints every clip name in the source animation libraries (to pick names for "clips").</summary>
    public static void ListSources()
    {
        foreach (var src in L(Cfg, "anims"))
        {
            if (!ResourceLoader.Exists(src)) { GD.Print("[ANIMS] missing " + src); continue; }
            var inst = GD.Load<PackedScene>(src).Instantiate<Node>(); var ap = FindAp(inst);
            if (ap != null) GD.Print($"[ANIMS] {src}: " + string.Join(" ", ap.GetAnimationList().Select(n => { var s = n.ToString(); int b = s.IndexOf('|'); return b >= 0 ? s[(b + 1)..] : s; })));
            inst.Free();
        }
    }

    /// <summary>--bake-anims: merges the source libraries at the animation rig's own hip height and saves only the clips in use.</summary>
    public static void Bake()
    {
        var used = WantedClips();   // data/avatar.json "clips" and the clips attack animations are cut from (AvatarMotion.cs)
        var lib = Merge(JsonUtil.F(Cfg, "animPelvis", .9167f), used);
        var err = ResourceSaver.Save(lib, Baked, ResourceSaver.SaverFlags.Compress);
        GD.Print($"[AVATAR] baked {lib.GetAnimationList().Count} clips to {Baked}: {err}");
    }

    /// <summary>Both source libraries merged: tracks re-pathed to our skeleton, root motion dropped, only the pelvis keeps its
    /// position track (scaled to hip height tgt), so limbs keep the body's own proportions. only = keep just these clips.</summary>
    static AnimationLibrary Merge(float tgt, HashSet<string>? only)
    {
        var lib = new AnimationLibrary();
        foreach (var src in L(Cfg, "anims"))
        {
            if (!ResourceLoader.Exists(src)) continue;
            var inst = GD.Load<PackedScene>(src).Instantiate<Node>();
            var ap = (AnimationPlayer?)inst.FindChild("AnimationPlayer", true, false) ?? FindAp(inst); var ssk = (Skeleton3D?)inst.FindChild("Skeleton3D", true, false);
            if (ap == null || ssk == null) { inst.Free(); continue; }
            bool fbx = src.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase); float unit = fbx ? 100f : 1f;
            int sp = ssk.FindBone("pelvis"); float k = sp >= 0 ? tgt / (ssk.GetBoneRest(sp).Origin.Z * unit) : 1f;
            foreach (var name in ap.GetAnimationList())
            {
                string clean = name.ToString(); int bar = clean.IndexOf('|'); if (bar >= 0) clean = clean[(bar + 1)..];
                // root-motion clips only when asked for by name (their travel is dropped with the root track, so they play in place)
                if ((clean.EndsWith("_RM") && !(UseSources || (only != null && only.Contains(clean)))) || clean.Contains("TPose") || lib.HasAnimation(clean) || (only != null && !only.Contains(clean))) continue;
                var a = (Animation)ap.GetAnimation(name).Duplicate(true);
                if (clean.EndsWith("_RM"))   // root motion: keep the root's travel as a curve before its track is dropped (AvatarMotion.cs)
                    for (int t = 0; t < a.GetTrackCount(); t++)
                    {
                        string path = a.TrackGetPath(t).ToString(); int colon = path.IndexOf(':');
                        if (colon >= 0 && path[(colon + 1)..] == "root" && a.TrackGetType(t) == Animation.TrackType.Position3D) { KeepRootCurve(a, t, unit * k); break; }
                    }
                for (int t = a.GetTrackCount() - 1; t >= 0; t--)
                {
                    string path = a.TrackGetPath(t).ToString(); int colon = path.IndexOf(':'); string bone = colon >= 0 ? path[(colon + 1)..] : "";
                    var type = a.TrackGetType(t);
                    if (bone == "" || bone == "root" || type == Animation.TrackType.Scale3D || (type == Animation.TrackType.Position3D && bone != "pelvis")) { a.RemoveTrack(t); continue; }
                    a.TrackSetPath(t, "Armature/Skeleton3D:" + bone);
                    if (type == Animation.TrackType.Position3D)
                        for (int i = 0; i < a.TrackGetKeyCount(t); i++) a.TrackSetKeyValue(t, i, (Vector3)a.TrackGetKeyValue(t, i) * unit * k);
                }
                lib.AddAnimation(clean, a);
            }
            inst.Free();
        }
        return lib;
    }
    static AnimationPlayer? FindAp(Node n) { foreach (var c in n.GetChildren()) { if (c is AnimationPlayer a) return a; if (FindAp(c) is { } x) return x; } return null; }

    // ------------------------------------------------------------------ attack animations (data/avatar.json "attackAnims")
    /// <summary>A named attack animation: a slice of a library clip (from..to, as fractions), maybe reversed; hit = when the blow lands in it (0..1).</summary>
    public class AttackAnim { public string Clip = ""; public float From, To = 1, Hit = .5f; public bool Reverse; }
    static Dictionary<string, AttackAnim>? _atkDefs;
    public static Dictionary<string, AttackAnim> AttackDefs()
    {
        if (_atkDefs != null) return _atkDefs; _atkDefs = new();
        if (!Cfg.TryGetProperty("attackAnims", out var aa)) return _atkDefs;
        foreach (var p in aa.EnumerateObject())
        {
            if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue; var e = p.Value;
            _atkDefs[p.Name] = new AttackAnim { Clip = S(e, "clip"), From = JsonUtil.F(e, "from", 0), To = JsonUtil.F(e, "to", 1), Hit = JsonUtil.F(e, "hit", .5f), Reverse = e.TryGetProperty("reverse", out var r) && r.ValueKind == JsonValueKind.True };
        }
        return _atkDefs;
    }
    /// <summary>Attack animations by number (1-based, 0 = none) for the network: the same order on every machine (it is the data file's order).</summary>
    static List<string>? _atkOrder;
    public static int AttackIndex(string id) { _atkOrder ??= AttackDefs().Keys.ToList(); return _atkOrder.IndexOf(id) + 1; }
    public static string AttackIdAt(int i) { _atkOrder ??= AttackDefs().Keys.ToList(); return i >= 1 && i <= _atkOrder.Count ? _atkOrder[i - 1] : ""; }
    /// <summary>Animation name of an attack animation in the library.</summary>
    public static string AtkName(string id) => "atk_" + id;
    /// <summary>Set by the owner: a two-handed weapon held with both hands (the guard is clips.idleTwoHand).</summary>
    public bool TwoHanded;
    public bool HasAtk(string id) => _ap != null && _ap.HasAnimation(AtkName(id));
    /// <summary>The two-handed counterpart of an attack animation (data/avatar.json "twoHandAnims"), or the animation itself when it has none.</summary>
    public static string TwoHandAnim(string id) =>
        Cfg.TryGetProperty("twoHandAnims", out var m) && S(m, id) is { Length: > 0 } t && AttackDefs().ContainsKey(t) ? t : id;
    /// <summary>Cuts every attack animation out of its source clip (sampled at 30 frames a second) and adds it to the library.</summary>
    static void AddAttackAnims(AnimationLibrary lib) { foreach (var _ in AttackAnimSteps(lib)) { } }
    /// <summary>AddAttackAnims one attack at a time (yields after each one cut), for the warm-up spread over frames.</summary>
    static IEnumerable<int> AttackAnimSteps(AnimationLibrary lib)
    {
        foreach (var (id, d) in AttackDefs().ToList())
        {
            if (!lib.HasAnimation(d.Clip) || lib.HasAnimation(AtkName(id))) continue;
            var src = lib.GetAnimation(d.Clip); float len = (float)src.Length, t0 = Mathf.Clamp(d.From, 0, 1) * len, t1 = Mathf.Clamp(d.To, 0, 1) * len;
            if (t1 - t0 < .05f) continue;
            var a = new Animation { Length = t1 - t0, LoopMode = Animation.LoopModeEnum.None };
            for (int t = 0; t < src.GetTrackCount(); t++)
            {
                var type = src.TrackGetType(t); if (type != Animation.TrackType.Rotation3D && type != Animation.TrackType.Position3D) continue;
                int nt = a.AddTrack(type); a.TrackSetPath(nt, src.TrackGetPath(t)); a.TrackSetInterpolationType(nt, Animation.InterpolationType.Linear);
                int frames = Mathf.Max(2, Mathf.CeilToInt((t1 - t0) * 30f));
                for (int f = 0; f <= frames; f++)
                {
                    float at = t0 + (t1 - t0) * f / frames, key = d.Reverse ? (t1 - at) : (at - t0);
                    if (type == Animation.TrackType.Rotation3D) a.RotationTrackInsertKey(nt, key, src.RotationTrackInterpolate(t, at));
                    else a.PositionTrackInsertKey(nt, key, src.PositionTrackInterpolate(t, at));
                }
            }
            SliceRootCurve(src, a, t0, t1, d.Reverse);   // the slice of a root-motion clip keeps its travel timing
            lib.AddAnimation(AtkName(id), a);
            yield return 1;
        }
    }
    /// <summary>
    /// Plays an attack animation so its blow lands when the attack deals damage: the clip runs at the speed that brings its own hit moment
    /// to hitAt seconds (then keeps that pace). Returns false if there is no such animation (the caller falls back to the old clips).
    /// </summary>
    public bool PlayAttack(string id, float hitAt, bool restart, float blend = -1f, float pause = 0f, float follow = -1f)
    {
        if (_ap == null || !AttackDefs().TryGetValue(id, out var d)) return false;
        string n = AtkName(id); if (!_ap.HasAnimation(n)) return false;
        if (n == Cur && !restart && (_wOn || _ap.IsPlaying())) return true;
        if (n == Cur && !restart) return true;   // its follow-through is over: the caller moves on to the recovery (never replay it)
        float len = (float)_ap.GetAnimation(n).Length, hit = d.Reverse ? 1 - d.Hit : d.Hit;
        bool same = n == Cur;
        _ap.SpeedScale = 1f; _ap.Play(n, blend < 0 ? Blend("toAttack", .1f) : blend, 1f); if (same) _ap.Seek(0, true); Cur = n; _rev = false;
        // the time warp (AvatarMotion.cs WarpC): an eased lead-in through the coil, a short snap of a strike landing at hitAt, a quick follow-through
        // (over `follow` seconds when the caller knows how long the swing and its recovery last)
        _wOn = true; _wName = n; _wEl = 0; _wH = hit * len; _wT = Mathf.Max(.05f, hitAt); _wLen = len; _wPause = pause; _wOff = 0; _wFollow = follow;
        // a lead-in that would have to play faster than anim.leadMax starts further into the coil (at most anim.skipMax of it) instead of
        // whipping through the whole wind-up (was: rates.strikeMax 1.4 on the whole way to the hit, skipMax 0.7)
        float leadT = Mathf.Max(.01f, _wT - SnapT(_wT)), coil = CoilClip(_wH), off = pause > 0 ? 0 : Mathf.Max(0, coil - Tune.F("anim.leadMax", 2f) * leadT);
        if (off > .01f) { off = Mathf.Min(off, coil * Tune.F("anim.skipMax", .75f)); _ap.Seek(off, true); _wOff = off; _wH -= off; }
        return true;
    }
    /// <summary>The attack already playing (started early, e.g. the heavy wind-up while the press gathers) now lands its blow hitIn seconds from now; the warp carries on from where it is.</summary>
    /// <summary>Holds an action's clip once it reaches frac of its length (a guard pose kept while the key is held); call after Play each frame.</summary>
    public void HoldAt(string key, float frac)
    {
        if (_ap == null) return; string n = Have(Clip(key)); if (Cur != n || !_ap.HasAnimation(n)) return;
        if (_ap.CurrentAnimationPosition >= _ap.GetAnimation(n).Length * frac) _ap.SpeedScale = 0f;
    }
    /// <summary>Jumps the current clip back to frac of its length and lets it run on (a blocked blow knocks the guard back, then it settles again).</summary>
    public void Recoil(string key, float frac) { if (_ap == null) return; string n = Have(Clip(key)); if (Cur != n || !_ap.HasAnimation(n)) return; _ap.Seek(_ap.GetAnimation(n).Length * frac, true); _ap.SpeedScale = 1f; }
    public void RetimeAttack(float hitIn, float follow = -1f) { if (_wOn) { _wT = Mathf.Max(_wEl + .05f, _wEl + hitIn); _wFollow = follow; } }
    /// <summary>Plays a recovery (follow-through) animation over this many seconds, kept near its natural rate (data/avatar.json rates.rec).</summary>
    public void PlayRecovery(string id, float secs)
    {
        if (_ap == null || !AttackDefs().ContainsKey(id)) return; string n = AtkName(id); if (!_ap.HasAnimation(n) || n == Cur) return;
        var (lo, hi) = FitBand("rec");
        _ap.SpeedScale = 1f; _ap.Play(n, Blend("toRec", .2f), Mathf.Clamp((float)_ap.GetAnimation(n).Length / Mathf.Max(.1f, secs), lo, hi)); Cur = n; _rev = false;
    }

    public string Cur = "";
    /// <summary>Clip name for an action key in data/avatar.json "clips" (a list = combo steps). A clip this body lacks (not baked yet) falls back
    /// along data/avatar.json "clipFallback" (Roll_RM -> Roll, Crouch_* -> none, ...).</summary>
    public static string Clip(string key, int step = 0)
    {
        if (!Cfg.GetProperty("clips").TryGetProperty(key, out var v)) return key;
        if (v.ValueKind == JsonValueKind.Array) { int n = v.GetArrayLength(); return n == 0 ? key : v[step % n].GetString() ?? key; }
        return v.GetString() ?? key;
    }
    string Have(string n)
    {
        for (int i = 0; i < 4 && _ap != null && !_ap.HasAnimation(n); i++)
            if (Cfg.TryGetProperty("clipFallback", out var f) && f.TryGetProperty(n, out var nx) && nx.ValueKind == JsonValueKind.String) n = nx.GetString() ?? n; else break;
        return n;
    }
    /// <summary>Plays an action (clip key or clip name). fit &gt; 0 stretches it to that many seconds, within its natural band (data/avatar.json
    /// rates.fit); restart replays it. A finished one-shot asked for again holds its last pose instead of starting over.</summary>
    public void Play(string key, float blend = .18f, float fit = 0, bool restart = false, int step = 0, bool reverse = false)
    {
        if (_ap == null) return; string n = Have(Clip(key, step)); if (!_ap.HasAnimation(n)) return;
        if (n == Cur && !restart && reverse == _rev && _ap.IsPlaying()) { if (fit <= 0 && !_wOn) _ap.SpeedScale = 1f; return; }
        if (n == Cur && !restart && reverse == _rev && _ap.GetAnimation(n).LoopMode == Animation.LoopModeEnum.None) return;   // ended: hold it (death)
        _ap.SpeedScale = 1f;   // Move sets the gait scale after this; one-shots play at their own fitted rate
        var (lo, hi) = FitBand(key);
        float sp = fit > 0 ? Mathf.Clamp((float)_ap.GetAnimation(n).Length / fit, lo, hi) : 1f;
        bool same = n == Cur; _ap.Play(n, blend, reverse ? -sp : sp, reverse); if (restart && same) _ap.Seek(reverse ? _ap.GetAnimation(n).Length : 0, true); Cur = n; _rev = reverse;
    }
    bool _rev;
    public float Speed { set { if (_ap != null) _ap.SpeedScale = value; } }

    // ------------------------------------------------------------------ helpers for callers
    /// <summary>An item-like stand-in for NPC / enemy outfits from data/avatar.json ("armor": "Plate" ...).</summary>
    public static Func<string, Item?> Outfit(JsonElement o)
    {
        var d = new Dictionary<string, Item?>();
        foreach (var s in new[] { "armor", "head", "hands", "feet", "shield", "cape" }) if (S(o, s) != "") d[s] = new Item { Name = S(o, s), Slot = s };
        return s => d.GetValueOrDefault(s);
    }
    public static JsonElement? Npc(string role) => Cfg.GetProperty("npcs").TryGetProperty(role, out var v) ? v : null;
    public static JsonElement? Foe(string type) => Cfg.GetProperty("enemies").TryGetProperty(type, out var v) ? v : null;
    public static string Str(JsonElement e, string k, string d = "") => S(e, k, d);
}

/// <summary>
/// Head / neck / chest look-at (60/30/10 %) toward the lock target, else the nearest enemy within 10 m in front, else the camera direction (local hero only);
/// plus a body roll into turns while running (max 8 deg). Runs after the animation, damped, faded out during one-shot clips (attacks, rolls, hits).
/// </summary>
public partial class HeadLook : SkeletonModifier3D
{
    public Avatar Av = null!;
    int _head = -1, _neck = -1, _chest = -1, _sp1 = -1, _sp2 = -1; bool _init, _local;
    float _yaw, _pitch, _lean, _w, _scan, _lastY, _wanY, _wanP; bool _hasLast; Vector3 _lastPos;
    Vector3? _tgt;
    /// <summary>Extra yaw (radians) added to the head target; driven by the idle glance.</summary>
    public float Glance;
    int _pelvis = -1, _clavL = -1, _clavR = -1; float _iw, _spd, _camY, _camQuiet, _wsT = 4f, _gT = 6f, _wsPh = 1f, _wsSide = 1f, _gHold, _gGoal, _bt; bool _hasSp, _enemyTgt;

    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null || Av == null || !GodotObject.IsInstanceValid(Av)) return;
        if (!_init)
        {
            _init = true; _head = sk.FindBone("Head"); _neck = sk.FindBone("neck_01"); _chest = sk.FindBone("spine_03"); _sp1 = sk.FindBone("spine_01"); _sp2 = sk.FindBone("spine_02"); _pelvis = sk.FindBone("pelvis"); _clavL = sk.FindBone("clavicle_l"); _clavR = sk.FindBone("clavicle_r");
            for (Node? n = Av; n != null; n = n.GetParent()) if (n is Player) { _local = true; break; }
        }
        if (_head < 0) return;
        if (!_local)
        {   // enemies / NPCs: no look-at, breathing or glance; lean into turns only, and nothing at all when far from the camera
            var cam0 = GetViewport().GetCamera3D();
            if (cam0 == null || cam0.GlobalPosition.DistanceSquaredTo(Av.GlobalPosition) > 625f) { _hasLast = false; return; }
            float dt0 = Mathf.Clamp((float)delta, 0.0001f, .1f); var p0 = Av.GlobalPosition; float y0 = Av.GlobalRotation.Y; float l0 = 0;
            if (_hasLast) { float dy = Mathf.Wrap(y0 - _lastY, -Mathf.Pi, Mathf.Pi) / dt0; float sp = new Vector2(p0.X - _lastPos.X, p0.Z - _lastPos.Z).Length() / dt0; if (sp < 14f) l0 = Mathf.Clamp(-dy * Mathf.Min(sp, 8f) * .008f, -.14f, .14f); }
            _lastY = y0; _lastPos = p0; _hasLast = true;
            _lean = Mathf.Lerp(_lean, l0, 1f - Mathf.Exp(-8f * dt0));
            if (Mathf.Abs(_lean) > .002f) { Roll(sk, _sp1, _lean * .5f); Roll(sk, _sp2, _lean * .5f); }
            return;
        }
        float dt = Mathf.Clamp((float)delta, 0.0001f, .1f); float k = 1f - Mathf.Exp(-8f * dt);
        _w = Mathf.MoveToward(_w, Av.Busy ? 0f : 1f, dt * 4f);

        // ---- lean into turns: yaw rate x ground speed
        float y = Av.GlobalRotation.Y; var pos = Av.GlobalPosition; float lean = 0;
        if (_hasLast)
        {
            float dy = Mathf.Wrap(y - _lastY, -Mathf.Pi, Mathf.Pi) / dt; float sp = new Vector2(pos.X - _lastPos.X, pos.Z - _lastPos.Z).Length() / dt;
            _spd = sp; _hasSp = true;
            if (sp < 14f) lean = Mathf.Clamp(-dy * Mathf.Min(sp, 8f) * .008f, -.14f, .14f);
        }
        _lastY = y; _lastPos = pos; _hasLast = true;
        _lean = Mathf.Lerp(_lean, lean, k);

        // ---- look target
        var gi = sk.GlobalTransform.AffineInverse(); Vector3 hp = sk.GetBoneGlobalPose(_head).Origin; var hw = sk.GlobalTransform * hp;
        _scan -= dt;
        if (_scan <= 0)
        {
            _scan = .25f; _tgt = null; _enemyTgt = false;
            if (_local)
            {
                var t = Targeting.Current; float best = 100f; Vector3 f = -Av.GlobalBasis.Z;
                if (t != null && GodotObject.IsInstanceValid(t) && !t.Dead) _tgt = t.GlobalPosition + Vector3.Up * 1.5f;
                else foreach (var n in GetTree().GetNodesInGroup("enemies"))
                    if (n is Enemy e && !e.Dead && e.Active)
                    {
                        var d = e.GlobalPosition - Av.GlobalPosition; d.Y = 0; float dd = d.LengthSquared();
                        if (dd < best && dd > .01f && f.Dot(d.Normalized()) > .34f) { best = dd; _tgt = e.GlobalPosition + Vector3.Up * 1.5f; }
                    }
                _enemyTgt = _tgt != null;
                if (_tgt == null) { var cam =GetViewport().GetCamera3D(); if (cam != null) _tgt = hw + (-cam.GlobalBasis.Z) * 6f; }
            }
        }
        float wy = 0, wp = 0;
        if (_tgt != null)
        {
            var d = (gi * _tgt.Value - hp); if (d.LengthSquared() > .01f)
            {
                d = d.Normalized(); wy = Mathf.Atan2(d.X, d.Z); wp = Mathf.Asin(Mathf.Clamp(d.Y, -1f, 1f));   // skeleton space: model faces +Z
                float lim = Mathf.DegToRad(70f);
                if (Mathf.Abs(wy) > Mathf.Pi * .75f) wy = 0;   // behind: look ahead instead of snapping round
                wy = Mathf.Clamp(wy, -lim, lim); wp = Mathf.Clamp(wp, -Mathf.DegToRad(30f), Mathf.DegToRad(30f));
            }
        }
        _pitch = Mathf.Lerp(_pitch, wp, k);

        // ---- idle life (local hero only): breathing, weight shift, glance; fades out in 0.2 s on movement / one-shots / targets / camera motion
        if (_local)
        {
            float spd = _hasSp ? _spd : 99f; var cam2 = GetViewport().GetCamera3D(); float cy = cam2 != null ? cam2.GlobalRotation.Y : 0f;
            float cdy = Mathf.Abs(Mathf.Wrap(cy - _camY, -Mathf.Pi, Mathf.Pi)) / dt; _camY = cy;
            if (cdy > .15f) _camQuiet = 0f; else _camQuiet += dt;
            bool locked = Targeting.Current != null && GodotObject.IsInstanceValid(Targeting.Current) && !Targeting.Current.Dead;
            bool idle = spd < .3f && !Av.Busy && !locked;
            _iw = Mathf.MoveToward(_iw, idle ? 1f : 0f, dt * 5f);
            if (idle)
            {
                _wsT -= dt; _gT -= dt;
                if (_wsT <= 0f) { _wsT = (float)GD.RandRange(6.0, 10.0); _wsPh = 0f; _wsSide = GD.Randf() < .5f ? -1f : 1f; }
                if (_gT <= 0f)
                {
                    _gT = (float)GD.RandRange(8.0, 14.0);
                    if (!_enemyTgt && _camQuiet > 1f) { _gHold = 1.2f; _gGoal = Mathf.DegToRad((float)GD.RandRange(40.0, 60.0)) * (GD.Randf() < .5f ? -1f : 1f); }
                }
            }
            else { _gHold = 0f; }
            if (_wsPh < 1f) _wsPh = Mathf.Min(1f, _wsPh + dt / 1.5f);
            if (_gHold > 0f) _gHold -= dt;
            float gGoal = (_gHold > 0f && idle) ? _gGoal : 0f;
            Glance = Mathf.Lerp(Glance, gGoal, 1f - Mathf.Exp(-6f * dt));
            if (_iw > .001f)
            {
                _bt += dt;
                float br = Mathf.DegToRad(1.5f) * Mathf.Sin(_bt * Mathf.Tau * .25f) * _iw;
                var bq = new Quaternion(Vector3.Right, br);
                Set(sk, _chest, bq);
                if (_clavL >= 0) Set(sk, _clavL, bq); if (_clavR >= 0) Set(sk, _clavR, bq);
                if (_wsPh < 1f && _pelvis >= 0)
                {
                    float s = Mathf.Sin(_wsPh * Mathf.Pi); s = s * s * (3f - 2f * s) * _iw * _wsSide;   // eased in and out
                    Set(sk, _pelvis, new Quaternion(Vector3.Back, Mathf.DegToRad(3f) * s));
                    sk.SetBonePosePosition(_pelvis, sk.GetBonePosePosition(_pelvis) + new Vector3(.02f * s, 0, 0));
                }
            }
        }
        else Glance = 0f;
        wy = Mathf.Clamp(wy + Glance, -Mathf.DegToRad(110f), Mathf.DegToRad(110f));
        _yaw = Mathf.Lerp(_yaw, wy, k);

        float w = _w;
        if (w > .001f) { Apply(sk, _chest, .1f * w); Apply(sk, _neck, .3f * w); Apply(sk, _head, .6f * w); }
        if (Mathf.Abs(_lean) > .002f) { Roll(sk, _sp1, _lean * .5f); Roll(sk, _sp2, _lean * .5f); }
        // first person (CameraRig.FirstPerson): the right arm is carried up and forward so the hand and the held item show at the bottom
        // right of the view; faded out during one-shot clips (swings, digs, casts, bow draws), which reach into view on their own
        if (_uaR == -2) { _uaR = sk.FindBone("upperarm_r"); _laR = sk.FindBone("lowerarm_r"); _hR = sk.FindBone("hand_r"); }
        bool fp = Player.Instance is { } me && me.Av == Av && me.Rig is { } rg && rg.FirstPerson;
        // FpGear.cs: in first person only the arms and what the hands hold are drawn (the view model); the arm is carried up with the
        // weapon or tool (with the optional idle-weapon hiding on, only for a tool or rod), and lags a little behind fast turns (CameraRig.ArmSway)
        if (Player.Instance is { } me2 && me2.Av == Av) FpGear.Tick(Av, fp, dt);
        _fw = Mathf.MoveToward(_fw, fp && !Av.Busy && (!FpGear.On || FpGear.ToolHeld(Av)) ? 1f : 0f, dt * 5f);
        if (_fw > .001f && _uaR >= 0)
        {
            var sw = fp && Player.Instance?.Rig is { } swr ? swr.ArmSway : Vector2.Zero;
            float fpIn = Tune.F("fpGear.armIn", FpIn), fpUp = Tune.F("fpGear.armUp", FpUpper), fpLo = Tune.F("fpGear.elbow", FpLower);
            var qU = new Quaternion(Vector3.Up, (fpIn + sw.X) * _fw) * new Quaternion(Vector3.Right, (-fpUp + sw.Y) * _fw); var qL = new Quaternion(Vector3.Right, -fpLo * _fw);
            Set(sk, _uaR, qU);
            if (_laR >= 0) Set(sk, _laR, qL);
            if (_hR >= 0) Set(sk, _hR, (_laR >= 0 ? qL * qU : qU).Inverse());   // the hand keeps its animated angle, so the held item still points ahead
        }    }
    int _uaR = -2, _laR = -1, _hR = -1; float _fw;    const float FpUpper = 1.3f, FpLower = .55f, FpIn = .35f;   // radians forward about the shoulder / elbow, and in toward the middle (skeleton space)

    void Apply(Skeleton3D sk, int b, float frac)
    {
        if (b < 0) return;
        var q = new Quaternion(Vector3.Up, _yaw * frac) * new Quaternion(Vector3.Right, -_pitch * frac);
        Set(sk, b, q);
    }
    void Roll(Skeleton3D sk, int b, float ang) { if (b >= 0) Set(sk, b, new Quaternion(Vector3.Back, ang)); }
    /// <summary>Pre-multiplies a skeleton-space rotation onto a bone's animated global pose.</summary>
    static void Set(Skeleton3D sk, int b, Quaternion q)
    {
        int par = sk.GetBoneParent(b); var pg = par >= 0 ? sk.GetBoneGlobalPose(par).Basis.Orthonormalized() : Basis.Identity;
        var g = sk.GetBoneGlobalPose(b).Basis.Orthonormalized();
        sk.SetBonePoseRotation(b, (pg.Inverse() * (new Basis(q) * g)).GetRotationQuaternion().Normalized());
    }
}

/// <summary>Subtle fresnel rim on characters so they read against dark scenes: one shared unshaded additive overlay, driven by global uniforms.</summary>
public static partial class CharRim
{
    static bool _g; static ShaderMaterial? _mat;
    public static Material Mat => _mat ??= Make();
    static ShaderMaterial Make()
    {
        Init();
        return new ShaderMaterial { Shader = new Shader { Code = "shader_type spatial;\nrender_mode unshaded, blend_add, cull_back, depth_draw_never;\nglobal uniform float char_rim;\nglobal uniform vec4 char_rim_col;\nvoid fragment(){ float f = pow(1.0 - clamp(dot(normalize(NORMAL), normalize(VIEW)), 0.0, 1.0), 2.2); ALBEDO = char_rim_col.rgb * f * char_rim; }\n" } };
    }
    public static void Init()
    {
        if (_g) return; _g = true;
        RenderingServer.GlobalShaderParameterAdd("char_rim", RenderingServer.GlobalShaderParameterType.Float, 0.18f);
        RenderingServer.GlobalShaderParameterAdd("char_rim_col", RenderingServer.GlobalShaderParameterType.Vec4, new Vector4(.6f, .7f, .9f, 1));
    }
    /// <summary>night 0..1, realmT 0..1 (shadow realm), dungeon: torch-lit interiors (dark, warm rim).</summary>
    public static void Set(float night, float realmT, bool dungeon = false)
    {
        Init();
        float dark = dungeon ? 1f : Mathf.Clamp(night, 0, 1);
        float str = Mathf.Lerp(.15f, .25f, dark);
        var c = new Color(.62f, .74f, .95f).Lerp(new Color(.62f, .38f, 1f), realmT);
        if (dungeon) c = new Color(.95f, .72f, .5f);
        RenderingServer.GlobalShaderParameterSet("char_rim", str);
        RenderingServer.GlobalShaderParameterSet("char_rim_col", new Vector4(c.R, c.G, c.B, 1));
    }
    /// <summary>Put the rim overlay on every mesh under root that has no overlay yet.</summary>
    public static void Apply(Node root)
    {
        if (Game.Set.Quality < 2) return;
        var m = Mat; var list = new List<GeometryInstance3D>();
        void Walk(Node n) { foreach (var c in n.GetChildren()) { if (c is GeometryInstance3D g && g.MaterialOverlay == null && !g.HasMeta("norim") && !AlphaCut(g)) { g.MaterialOverlay = m; list.Add(g); } Walk(c); } }   // norim: alpha-cut cards (wing feathers, hair)
        Walk(root);
        if (list.Count > 0 && root is Node3D r3) root.AddChild(new RimLod { Root = r3, Meshes = list });
    }
    /// <summary>True when a mesh draws any alpha-tested or blended surface: the overlay has no alpha test and would light the whole card.</summary>
    static bool AlphaCut(GeometryInstance3D g)
    {
        if (g is not MeshInstance3D mi || mi.Mesh == null) return false;
        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            if (mi.GetActiveMaterial(s) is BaseMaterial3D b && b.Transparency != BaseMaterial3D.TransparencyEnum.Disabled) return true;
        return false;
    }
    /// <summary>Drops the rim overlay (an extra draw pass per surface) on characters farther than 40 m from the camera; checked every 0.5 s.</summary>
    sealed partial class RimLod : Node
    {
        public Node3D Root = null!; public List<GeometryInstance3D> Meshes = null!; double _t; bool _on = true;
        public override void _Ready() { _t = GD.Randf() * .5f; }
        public override void _Process(double dt)
        {
            _t -= dt; if (_t > 0) return; _t = .5;
            var cam = GetViewport()?.GetCamera3D(); if (cam == null || !GodotObject.IsInstanceValid(Root)) return;
            bool near = Root.GlobalPosition.DistanceSquaredTo(cam.GlobalPosition) < 40f * 40f;
            if (near == _on) return; _on = near;
            var m = Mat;
            foreach (var g in Meshes) if (GodotObject.IsInstanceValid(g)) { if (!near) { if (g.MaterialOverlay == m) g.MaterialOverlay = null; } else if (g.MaterialOverlay == null) g.MaterialOverlay = m; }
        }
    }
}

/// <summary>
/// Body proportions on bones, after the animation. F-35 race head size: scales the Head bone (the head, its face parts and head
/// attachments grow or shrink together). F-36 creator: HeadShape = the head's own x / y / z scale in model space (a broad build
/// keeps a normal head; face presets may reshape it); Shoulders = collarbone length (the upper arm bones are moved out along the
/// clavicles, no scale, so the arms keep their shape); Legs = thigh and shin length (shin and foot bones moved along their parents,
/// the pelvis lifted by the same amount so the feet stay on the ground). The animation clips only carry rotations (plus the pelvis
/// position), so these bone positions are free; the skeleton restores the unmodified pose after every update.
/// </summary>
public partial class BodyShape : SkeletonModifier3D
{
    public float Head = 1f, Shoulders = 1f, Legs = 1f; public Vector3 HeadShape = Vector3.One;
    int _head = -2, _pelvis = -1; Vector3 _headScale = Vector3.One; float _lift;
    readonly List<(int bone, Vector3 rest)> _arms = new(), _legs = new();
    void Init(Skeleton3D sk)
    {
        _head = sk.FindBone("Head"); _pelvis = sk.FindBone("pelvis");
        if (_head >= 0)
        {   // the model-space shape expressed on the bone's own axes (the Head bone is tilted a little)
            var b = sk.GetBoneGlobalRest(_head).Basis.Orthonormalized();
            _headScale = new Vector3((b.X * HeadShape).Length(), (b.Y * HeadShape).Length(), (b.Z * HeadShape).Length()) * Head;
        }
        if (Mathf.Abs(Shoulders - 1f) > .002f)
            foreach (var n in new[] { "upperarm_l", "upperarm_r" }) { int i = sk.FindBone(n); if (i >= 0) _arms.Add((i, sk.GetBoneRest(i).Origin)); }
        if (Mathf.Abs(Legs - 1f) > .002f && _pelvis >= 0)
        {
            float len = 0; int side = 0;
            foreach (var n in new[] { "calf_l", "foot_l", "calf_r", "foot_r" }) { int i = sk.FindBone(n); if (i < 0) continue; var r = sk.GetBoneRest(i).Origin; _legs.Add((i, r)); if (n.EndsWith("_l")) len += r.Length(); side++; }
            if (side == 4) _lift = len * (Legs - 1f); else _legs.Clear();   // both legs or nothing
        }
    }
    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null) return;
        if (_head == -2) Init(sk);
        if (_head >= 0) sk.SetBonePoseScale(_head, _headScale);
        foreach (var (bone, rest) in _arms) sk.SetBonePosePosition(bone, rest * Shoulders);
        if (_legs.Count > 0)
        {
            foreach (var (bone, rest) in _legs) sk.SetBonePosePosition(bone, rest * Legs);
            int par = sk.GetBoneParent(_pelvis); var pb = par >= 0 ? sk.GetBoneGlobalPose(par).Basis.Orthonormalized() : Basis.Identity;
            // skeleton space is Y-up. Added on top of the animated hip height; never twice (a held pose that nothing reset keeps its lift)
            var cur = sk.GetBonePosePosition(_pelvis);
            if (!cur.IsEqualApprox(_lifted)) { _lifted = cur + pb.Inverse() * new Vector3(0, _lift, 0); sk.SetBonePosePosition(_pelvis, _lifted); }
        }
    }
    Vector3 _lifted = new(float.MaxValue, 0, 0);
}
