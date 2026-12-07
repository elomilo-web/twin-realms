using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// "KayKit, made darker" (docs/KAYKIT.md): the hero, NPCs and humanoid enemies drawn as the KayKit Adventurers characters
/// (assets/models/char/KK_*.glb, re-bound onto the game's own skeleton by tools/kaykit/kk_chars.py, so every clip plays on them).
/// data/avatar.json "kaykit": use (false = the realistic bodies), models, which model by class / NPC role / enemy type, the height
/// the model is drawn at, and which of its parts only show with gear (helmets and hats with a head item, capes). The realistic
/// outfits, hair, face, ears, skin and race pieces are left off (they are fitted to the realistic body); held weapons and shields
/// stay on the hand bones as before.
/// </summary>
public partial class Avatar
{
    static JsonElement? KayCfg => Cfg.TryGetProperty("kaykit", out var k) && k.ValueKind == JsonValueKind.Object ? k : null;
    /// <summary>True when data/avatar.json kaykit.use is on (each avatar still falls back to the realistic body if its model is missing).</summary>
    public static bool KayKit => KayCfg is { } k && k.TryGetProperty("use", out var u) && u.ValueKind == JsonValueKind.True;
    /// <summary>
    /// Set before Build: which KayKit model to use. "npc:key1,key2,..." (data kaykit.npcs, first key found: NPC id, outfit role, role),
    /// "foe:type" (kaykit.enemies), "model:knight" (a model key); "" = a hero, by Look.Class (kaykit.byClass).
    /// </summary>
    public string KayRole = "";
    /// <summary>Extra colour multiplied over the KayKit model (Shadow-realm foes); null = none.</summary>
    public Color? KayTint;
    /// <summary>The KayKit model this avatar uses ("" = the realistic body).</summary>
    public string KayModel { get; private set; } = "";
    public bool IsKay => KayModel != "";
    float _kkScale = 1f;   // the KayKit model's own scale to kaykit.height (held items are scaled back by it)
    readonly List<MeshInstance3D> _kkHelm = new(), _kkCape = new(), _kkHead = new();
    readonly List<MeshInstance3D> _kcTop = new();   // race parts on top of the head (horns, fox ears): hidden under hats, hoods and helmets
    static readonly Dictionary<string, float> _kkTop = new();

    /// <summary>(model key, tint) from a kaykit map value: "knight", ["rogue", "ranger"] (picked by the hash), or { "model": ..., "tint": "rrggbb" }.</summary>
    static (string model, Color? tint) KayValue(JsonElement v, int hash)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.String: return (v.GetString() ?? "", null);
            case JsonValueKind.Array:
                int n = v.GetArrayLength(); return n == 0 ? ("", null) : KayValue(v[(int)((uint)hash % (uint)n)], hash / 7);
            case JsonValueKind.Object:
                string m = v.TryGetProperty("model", out var mv) ? KayValue(mv, hash).model : "";
                string t = S(v, "tint"); return (m, t != "" ? Color.FromHtml(t) : (Color?)null);
        }
        return ("", null);
    }

    /// <summary>Which KayKit model (and tint) this avatar gets; "" = none (kaykit off, nothing mapped, or the file missing).</summary>
    (string model, Color? tint) KayPick(Appearance ap, int hash)
    {
        if (KayCfg is not { } k) return ("", null);
        string section = "byClass"; var keys = new List<string>();
        if (KayRole.StartsWith("model:")) return (KayRole[6..], null);
        if (KayRole.StartsWith("npc:")) { section = "npcs"; keys.AddRange(KayRole[4..].Split(',')); }
        else if (KayRole == "" && ap.Class == "") section = "npcs";   // a body with no class and no role (arena crowd, dev stand-ins): a commoner
        else if (KayRole.StartsWith("foe:")) { section = "enemies"; keys.Add(KayRole[4..]); }
        else if (KayHero is { Length: > 0 } hero) return (hero, null);   // kaykit.hero: one model for every hero (the VRM anime hero, AvatarVrm.cs)
        else { if (ap.Female && k.TryGetProperty("byClassFemale", out var bf) && bf.TryGetProperty(ap.Class, out var fv)) return KayValue(fv, hash); keys.Add(ap.Class); }
        keys.Add("default");
        // World Lab: kaykit.npcTint { NPC id / role: "rrggbb" } colours a villager without changing its model entry
        Color? npcTint = null;
        if (section == "npcs" && k.TryGetProperty("npcTint", out var nt) && nt.ValueKind == JsonValueKind.Object)
            foreach (var key in keys) if (key != "" && S(nt, key) is { Length: > 0 } th) { try { npcTint = Color.FromHtml(th); } catch { } break; }
        if (k.TryGetProperty(section, out var map) && map.ValueKind == JsonValueKind.Object)
            foreach (var key in keys) if (key != "" && map.TryGetProperty(key, out var v)) { var r = KayValue(v, hash); if (r.model != "") return npcTint is { } ntc ? (r.model, (r.tint ?? Colors.White) * ntc) : r; }
        return (S(k, "default"), null);
    }

    static string KayPath(string model) => KayCfg is { } k && k.TryGetProperty("models", out var m) ? S(m, model) : "";

    /// <summary>Height of the model's head top (hats and helmets not counted), in its own units, measured once per model.</summary>
    static float KayTop(string model, Node3D body)
    {
        if (_kkTop.TryGetValue(model, out var top)) return top;
        top = 0;
        foreach (var n in body.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D mi && mi.Mesh != null && (mi.Name.ToString().EndsWith("_Head") || mi.Name.ToString().EndsWith("_Body"))) top = Mathf.Max(top, mi.Mesh.GetAabb().End.Y);
        if (top < .2f) top = 2.2f;   // nothing measurable: the KayKit Adventurers' usual head top
        return _kkTop[model] = top;
    }

    static float KF(string k, float d) => KayCfg is { } c ? JsonUtil.F(c, k, d) : d;
    static Vector3 KV(string obj, string k, Vector3 d) => KayCfg is { } c && c.TryGetProperty(obj, out var o) && o.ValueKind == JsonValueKind.Object ? V(o, k, d) : d;
    static bool KList(string k, string part)
    {
        if (KayCfg is not { } c) return false;
        foreach (var s in L(c, k)) if (s == part) return true;
        return false;
    }

    /// <summary>
    /// Builds the KayKit body in place of the realistic one. Returns false (the caller builds the realistic body) when kaykit is off
    /// or the model is missing.
    /// </summary>
    bool BuildKay(Appearance ap, int hash)
    {
        if (!KayKit) return false;
        var (model, tint) = KayPick(ap, hash);
        string path = model != "" ? KayPath(model) : "";
        if (path == "" || !ResourceLoader.Exists(path)) { if (model != "") GD.PrintErr("[AVATAR] kaykit model missing: " + model + " " + path); return false; }
        KayModel = model; _libKey = "kk_" + model;
        var ps = GD.Load<PackedScene>(path); TMark("load");
        Body = ps.Instantiate<Node3D>(); Body.Name = "Body"; AddChild(Body);
        Body.Rotation = new Vector3(0, Mathf.Pi, 0);   // glTF faces +Z, the game faces -Z
        TMark("body");
        _sk = (Skeleton3D)Body.FindChild("Skeleton3D", true, false)!;
        if (_sk.FindBone("Head") >= 0) _sk.AddChild(new HeadLook { Name = "HeadLook", Av = this });
        KayShape(ap);
        Color? mul = tint; if (KayTint is { } kt) mul = (mul ?? Colors.White) * kt;
        bool kc = _kc = KayRaceKit(ap);   // the chibi class heroes (KC_*.glb): race parts, race colours, male / female hair
        TMark("shape+race");
        if (kc) KcFace(ap);   // the creator's eyes, brows, mouth and cheeks on the chibi head (AvatarFace.cs), before it is coloured
        TMark("face");
        foreach (var c in _sk.GetChildren())
        {
            if (c is not MeshInstance3D mi) continue;
            string nm = mi.Name.ToString(), part = nm.Contains('_') ? nm[(nm.LastIndexOf('_') + 1)..] : nm;
            if (nm.StartsWith("Race_")) part = "Race";
            if (KList("hideWithHelm", part)) { _kkHelm.Add(mi); _kkHead.Add(mi); mi.Visible = false; if (part == "Helmet") _kkFullHelm = true; }
            else if (KList("capeParts", part)) _kkCape.Add(mi);
            else if (part == "Head" || part == "Mask" || part == "Race" || part == "Locks") _kkHead.Add(mi);   // Locks = a VRM hero's hair
            else if (part == "Hair" || part == "HairF") { _kkHead.Add(mi); _kkHair.Add(mi); mi.Visible = (part == "HairF") == ap.Female; }
            if (kc) KayRecolour(mi, ap);   // leaves its own copies as surface overrides
            if (mul is { } m)
                for (int s = 0; s < (mi.Mesh?.GetSurfaceCount() ?? 0); s++)
                {
                    // shared tinted materials (MatCache): the override may itself be shared (KayRecolour), so it is swapped, never changed
                    if (mi.GetSurfaceOverrideMaterial(s) is BaseMaterial3D own) mi.SetSurfaceOverrideMaterial(s, MatCache.Tinted(own, m));
                    else if (mi.GetActiveMaterial(s) is BaseMaterial3D b) mi.SetSurfaceOverrideMaterial(s, MatCache.Tinted(b, m));
                }
        }
        TMark("colours");
        if (KayPlain(model)) VrmSetup();   // a VRM hero: cut-out materials, swinging hair / chest / skirt (AvatarVrm.cs)
        if (kc) KcHair(ap);   // the creator's hair style: which hair part shows, plus its toy pieces (AvatarHead.cs)
        TMark("hair");
        foreach (var mi in _kkCape) CapeRig(mi);   // the cape swings on its own bone and stays clear of the legs (AvatarCape.cs)
        TMark("cape");
        return true;
    }

    readonly List<MeshInstance3D> _kkHair = new();
    bool _kkFullHelm;

    /// <summary>
    /// Chibi class heroes (tools/kaykit/kk_heroes.py, KC_*.glb): when the model has a female hair part, the race kit
    /// (kaykit.raceParts, KC_RaceParts.glb) lends its Race_* meshes for this body's ears, horns, tail, wings, tusks, beard and race
    /// extra; they are moved onto this skeleton (same bones). False = not such a model.
    /// </summary>
    bool KayRaceKit(Appearance ap)
    {
        bool isKc = false;
        foreach (var c in _sk.GetChildren()) if (c is MeshInstance3D mi && mi.Name.ToString().EndsWith("_HairF")) { isKc = true; break; }
        if (!isKc) return false;
        string kit = KayCfg is { } k ? S(k, "raceParts") : "";
        if (kit == "" || !ResourceLoader.Exists(kit)) return true;
        var want = new HashSet<string> { "Race_Ears_" + (ap.Ears != "" ? ap.Ears : "human") };
        if (ap.HornKind != "") want.Add("Race_Horns_" + ap.HornKind);
        if (ap.Tail != "") want.Add("Race_Tail_" + ap.Tail);
        if (ap.Wings != "") want.Add("Race_Wings_" + ap.Wings);
        if (ap.Tusks) want.Add("Race_Tusks");
        if (ap.Beard) want.Add("Race_Beard");
        if (ap.Race != "") want.Add("Race_Extra_" + ap.Race);
        // the kit's meshes are read once (PartsOf) and new mesh nodes made from them: instancing the whole kit (every race's parts) for
        // every hero, villager and creator preview, to keep three of its meshes, was a large share of a body's build
        _kcTop.Clear();
        foreach (var t in PartsOf(kit))
            if (want.Contains(t.Name)) { var mi = AddPartTpl(t); if (t.Name.StartsWith("Race_Horns_") || t.Name == "Race_Ears_fox") _kcTop.Add(mi); }
        return true;
    }

    // ---------------------------------------------------------------- skinned parts on the game's rig, read once per file
    /// <summary>One skinned mesh of a part file (race kit, chibi gear): what a new mesh node needs to look like the file's own.</summary>
    sealed class PartTpl
    {
        public string Name = ""; public Mesh? Mesh; public Skin? Skin; public Transform3D Xf = Transform3D.Identity; public Material? MatOverride;
        public Material?[] Over = Array.Empty<Material?>(); public GeometryInstance3D.ShadowCastingSetting Cast = GeometryInstance3D.ShadowCastingSetting.On; public bool Visible = true;
    }
    static readonly Dictionary<string, List<PartTpl>> _partTpl = new();
    /// <summary>The skinned meshes under a part file's Skeleton3D (the file is instanced once, read, and freed; the resources stay shared).</summary>
    static List<PartTpl> PartsOf(string path)
    {
        if (_partTpl.TryGetValue(path, out var l)) return l;
        l = new List<PartTpl>();
        var src = GD.Load<PackedScene>(path).Instantiate<Node3D>();
        if (src.FindChild("Skeleton3D", true, false) is Skeleton3D sk)
            foreach (var c in sk.GetChildren())
                if (c is MeshInstance3D mi)
                {
                    var t = new PartTpl { Name = mi.Name.ToString(), Mesh = mi.Mesh, Skin = mi.Skin, Xf = mi.Transform, MatOverride = mi.MaterialOverride, Cast = mi.CastShadow, Visible = mi.Visible };
                    int n = mi.GetSurfaceOverrideMaterialCount(); t.Over = new Material?[n];
                    for (int s = 0; s < n; s++) t.Over[s] = mi.GetSurfaceOverrideMaterial(s);
                    l.Add(t);
                }
        src.Free();
        _partTpl[path] = l; return l;
    }
    /// <summary>A new mesh node from a part template, skinned to this body's skeleton.</summary>
    MeshInstance3D AddPartTpl(PartTpl t)
    {
        var mi = new MeshInstance3D { Name = t.Name, Mesh = t.Mesh, Skin = t.Skin, Transform = t.Xf, MaterialOverride = t.MatOverride, CastShadow = t.Cast, Visible = t.Visible };
        for (int s = 0; s < t.Over.Length; s++) if (t.Over[s] != null) mi.SetSurfaceOverrideMaterial(s, t.Over[s]);
        _sk.AddChild(mi); mi.Skeleton = mi.GetPathTo(_sk);
        return mi;
    }

    /// <summary>Race colours on a chibi class hero: materials KC_Skin, KC_Hair, KC_Eyes take the race's skin, hair and eye colours
    /// (glowing eyes for glow races).</summary>
    static void KayRecolour(MeshInstance3D mi, Appearance ap)
    {
        for (int s = 0; s < (mi.Mesh?.GetSurfaceCount() ?? 0); s++)
        {
            if (mi.GetActiveMaterial(s) is not BaseMaterial3D b) continue;
            string n = b.ResourceName;
            Color? col = n.StartsWith("KC_Skin") ? ap.Skin : n.StartsWith("KC_Hair") ? ap.Hair : n.StartsWith("KC_Eyes") ? ap.Eyes : null;
            if (col is not { } cc) continue;
            bool glowEye = n.StartsWith("KC_Eyes") && ap.GlowEyes;
            // shared per (material, colour, glow) (MatCache): every hero / villager / foe of that race colour draws one
            var d = MatCache.Variant(b, "kcrc|" + MatCache.Hex(cc) + (glowEye ? "|g" : ""), x =>
            {
                x.AlbedoColor = cc;
                if (glowEye) { x.EmissionEnabled = true; x.Emission = cc; x.EmissionEnergyMultiplier = 2f; }
            });
            mi.SetSurfaceOverrideMaterial(s, d);
        }
    }

    /// <summary>The chibi proportions and the drawn height of a KayKit body (BuildKay, and again live from the World Lab: KayReshape).</summary>
    void KayShape(Appearance ap)
    {
        var (cH, cT, cL) = KayChibi(); var (cA, cHa, cF) = ChibiLimbs(); float cS = ChibiShoulders();
        if (KayPlain(KayModel)) { cH = cT = cL = cA = cHa = cF = cS = 1f; }   // kaykit.plain: the model's own proportions (VRM heroes)
        _kkScale = KF("height", 1.7f) / ChibiTop(_sk, KayTop(KayModel, Body), cH, cT, cL);
        Body.Scale = new Vector3(ap.Bulk, ap.Height, ap.Bulk) * _kkScale;   // race height and the creator's height / build sliders still apply
        // the race's head size and the creator's head size / head shape / leg length ride on the chibi proportions (they make the hero a
        // little taller or shorter; kaykit.height stays the plain chibi's head top)
        float hH = cH * ap.HeadScale, hL = cL * ap.Legs;
        if (_sk.FindBone("Head") >= 0 && (Mathf.Abs(hH - 1f) > .005f || Mathf.Abs(hL - 1f) > .005f || Mathf.Abs(cS - 1f) > .005f || !ap.HeadShape.IsEqualApprox(Vector3.One)))
            _sk.AddChild(new BodyShape { Name = "BodyShape", Head = hH, Legs = hL, Shoulders = cS, HeadShape = ap.HeadShape });   // chibi proportions: head, legs, shoulder width (after the animation)
        if (Mathf.Abs(cT - 1f) > .005f) _sk.AddChild(new KayTorso { Name = "KayTorso", Torso = cT });
        if (Mathf.Abs(cA - 1f) > .005f || Mathf.Abs(cHa - 1f) > .005f || Mathf.Abs(cF - 1f) > .005f) _sk.AddChild(new KayLimbs { Name = "KayLimbs", Arms = cA, Hands = cHa, Feet = cF });
    }

    /// <summary>
    /// Dev (World Lab pick & edit): lays the KayKit proportions (kaykit.chibi, kaykit.height) and the held-item size (kaykit.weaponScale)
    /// over this body again, live. Call ResetCfg first so an edit is read.
    /// </summary>
    public void KayReshape()
    {
        if (!IsKay || _sk == null || !IsInstanceValid(_sk) || Body == null || !IsInstanceValid(Body)) return;
        foreach (var c in _sk.GetChildren()) if (c is BodyShape or KayTorso or KayLimbs) { _sk.RemoveChild(c); c.QueueFree(); }
        KayShape(Look); CapeLast();
        foreach (var slot in new[] { "weapon", "shield", "tool", "held" })
            foreach (var n in SlotNodes(slot)) if (n is Node3D h && IsInstanceValid(h)) h.Scale = Vector3.One * (KF("weaponScale", 1f) / _kkScale);
    }

    /// <summary>World Lab: kaykit.chibi arms (upper arm and everything below), hands, feet; 1 = as made.</summary>
    static (float arms, float hands, float feet) ChibiLimbs()
    {
        if (KayCfg is not { } c || !c.TryGetProperty("chibi", out var ch) || ch.ValueKind != JsonValueKind.Object) return (1f, 1f, 1f);
        if (ch.TryGetProperty("use", out var u) && u.ValueKind == JsonValueKind.False) return (1f, 1f, 1f);
        return (Mathf.Clamp(JsonUtil.F(ch, "arms", 1f), .4f, 2f), Mathf.Clamp(JsonUtil.F(ch, "hands", 1f), .4f, 2.5f), Mathf.Clamp(JsonUtil.F(ch, "feet", 1f), .4f, 2.5f));
    }

    /// <summary>kaykit.chibi shoulders: how far out from the neck the arms hang (the clavicle-to-shoulder joint is stretched by it). The
    /// clips are made for a slim human, so on the wide KayKit torso the hanging arms sink into the chest unless the shoulders widen; 1 = as made.</summary>
    static float ChibiShoulders()
    {
        if (KayCfg is not { } c || !c.TryGetProperty("chibi", out var ch) || ch.ValueKind != JsonValueKind.Object) return 1f;
        if (ch.TryGetProperty("use", out var u) && u.ValueKind == JsonValueKind.False) return 1f;
        return Mathf.Clamp(JsonUtil.F(ch, "shoulders", 1f), .5f, 4f);
    }

    /// <summary>
    /// Bright chibi toy look (docs/KAYKIT.md, 2026-12-04): data/avatar.json kaykit.chibi = { use, head, torso, legs }. head scales the
    /// Head bone (head, hair, hats grow from the neck), torso shortens pelvis-to-neck, legs shorten thigh + shin. All 1 or use false =
    /// the plain KayKit proportions.
    /// </summary>
    static (float head, float torso, float legs) KayChibi()
    {
        if (KayCfg is not { } c || !c.TryGetProperty("chibi", out var ch) || ch.ValueKind != JsonValueKind.Object) return (1f, 1f, 1f);
        if (ch.TryGetProperty("use", out var u) && u.ValueKind == JsonValueKind.False) return (1f, 1f, 1f);
        return (Mathf.Clamp(JsonUtil.F(ch, "head", 1f), .5f, 2f), Mathf.Clamp(JsonUtil.F(ch, "torso", 1f), .5f, 1.5f), Mathf.Clamp(JsonUtil.F(ch, "legs", 1f), .5f, 1.5f));
    }

    /// <summary>
    /// The head top (model units) once the chibi proportions are applied, so kaykit.height still sets the drawn height: the head part
    /// above the Head joint grows by head, pelvis-to-neck shrinks by torso, and the hips drop by the leg shortening (BodyShape).
    /// </summary>
    static float ChibiTop(Skeleton3D sk, float top, float head, float torso, float legs)
    {
        float Y(string b) { int i = sk.FindBone(b); return i >= 0 ? sk.GetBoneGlobalRest(i).Origin.Y : float.NaN; }
        float t = top, hy = Y("Head"), ny = Y("neck_01"), py = Y("pelvis");
        if (!float.IsNaN(hy) && top > hy) t += (top - hy) * (head - 1f);
        if (!float.IsNaN(ny) && !float.IsNaN(py) && ny > py) t += (ny - py) * (torso - 1f);
        int cl = sk.FindBone("calf_l"), fl = sk.FindBone("foot_l");
        if (cl >= 0 && fl >= 0 && sk.FindBone("calf_r") >= 0 && sk.FindBone("foot_r") >= 0)
            t += (sk.GetBoneRest(cl).Origin.Length() + sk.GetBoneRest(fl).Origin.Length()) * (legs - 1f);
        return Mathf.Max(t, top * .3f);
    }

    /// <summary>Dress for a KayKit body: the model's own helmet / hat shows with a head item, its cape per kaykit.cape; on the plain
    /// chibi hero (KC_Base) every worn item shows its own chibi gear piece (data/kc_gear.json).</summary>
    void DressKay(Func<string, Item?> eq)
    {
        bool helm = eq("head") != null;
        if (KayPlain(KayModel)) DressVrm(eq);   // a VRM hero: an outfit in place of her own clothes (AvatarVrm.cs)
        bool hideHair = _kc && DressKayGear(eq);
        foreach (var mi in _kkHelm) if (IsInstanceValid(mi)) mi.Visible = helm;
        // horns and fox ears rise from the crown of the head: under a hat, hood or helmet they pierced its sides (autoplay 2026-12-06: horns
        // through a wizard hat, fox ears through the warlock hood). Open headwear (crowns, circlets) leaves them out.
        string hn = eq("head")?.Name.ToLowerInvariant() ?? "";
        bool covered = helm && !(hn.Contains("crown") || hn.Contains("circlet") || hn.Contains("tiara") || hn.Contains("diadem") || hn.Contains("halo") || hn.Contains("band"));
        foreach (var mi in _kcTop) if (IsInstanceValid(mi)) mi.Visible = !covered;
        // chibi class heroes: a full helmet hides the hair (hats and hoods sit on it); the female hair part shows for female bodies
        if (_kc) KcHairShow(helm && _kkFullHelm || hideHair, helm);   // the creator's hair style (AvatarHead.cs)
        else foreach (var mi in _kkHair)
            if (IsInstanceValid(mi)) mi.Visible = !(helm && _kkFullHelm) && !hideHair && mi.Name.ToString().EndsWith("_HairF") == Look.Female;
        var cp = eq("cape"); string mode = KayCfg is { } c ? S(c, "cape", "always") : "always";
        bool wings = cp != null && (cp.Wings || Rule("cape", cp.Name) is { } cr && S(cr, "proc") == "wings");
        foreach (var mi in _kkCape) if (IsInstanceValid(mi)) mi.Visible = !wings && (mode == "always" || cp != null);
        if (wings) { var (wf, we) = TwinRealms.Wings.Colors(cp); AddWings(wf, we); foreach (var n in SlotNodes("cape")) if (n is Node3D n3) GearFx.Apply(n3, cp!, false); RestoreFeathers(); }
    }

    // ---------------------------------------------------------------- chibi wings (Golden Wings, Scarletta's wing)
    // 2026-12-05 wing pass: KayKit bodies used to get the realistic feather wing (kit/armor/wing_angel.glb) sized and placed for the
    // realistic body, and FlapWings turned it about Y the wrong way for this model space (folded wings swung FORWARD round the arms).
    // Now: KC_Wing.glb (tools/kaykit/kk_heroes.py golden_wing / export_wing), one chunky toy wing for the left side (+X out, +Y up, -Z back,
    // origin = the root), mirrored for the right, rooted between the shoulder blades on spine_03 (data/avatar.json kaykit.wings).
    static readonly Vector3 KwFold = new(.1f, 1.15f, -.25f), KwFly = new(-.2f, .35f, .1f);
    float _kwX, _kwY, _kwZ; bool _kwInit; ulong _kwMs;

    /// <summary>The toy wings on a KayKit body; false = no wing model (the caller builds the old wings).</summary>
    bool KayWings(Color feather, Color edge, bool left, bool right, float span, float glow)
    {
        JsonElement kw = KayCfg is { } kc && kc.TryGetProperty("wings", out var w0) && w0.ValueKind == JsonValueKind.Object ? w0 : default;
        string path = kw.ValueKind == JsonValueKind.Object ? S(kw, "model", "res://assets/models/char/KC_Wing.glb") : "res://assets/models/char/KC_Wing.glb";
        if (!ResourceLoader.Exists(path)) return false;
        var wp = _kc ? KV("wings", "pos", new Vector3(.1f, .1f, -.27f)) : KV("wings", "posKK", new Vector3(.1f, .15f, -.42f));   // the Adventurers (Scarletta's Knight) have a deeper back
        if (kw.ValueKind == JsonValueKind.Object) span *= JsonUtil.F(kw, "span", 1f);
        string wk = MatCache.Hex(feather) + "|" + MatCache.Hex(edge) + "|" + glow.ToString("0.###");   // shared per (feather, edge, glow) (MatCache)
        var fm = MatCache.Get("kay.wing|" + wk, () => new StandardMaterial3D { AlbedoColor = feather.Lerp(Colors.White, .4f), Roughness = .5f, EmissionEnabled = glow > 0, Emission = feather, EmissionEnergyMultiplier = glow * .25f });
        var em = MatCache.Get("kay.wingEdge|" + wk, () => new StandardMaterial3D { AlbedoColor = edge.Lerp(feather, .35f), Metallic = .6f, Roughness = .3f, EmissionEnabled = glow > 0, Emission = edge, EmissionEnergyMultiplier = glow * .4f });
        var scene = GD.Load<PackedScene>(path);
        foreach (float s in new[] { 1f, -1f })
        {
            if (s > 0 && !left || s < 0 && !right) continue;
            var h = Holder("spine_03", new Vector3(s * wp.X, wp.Y, wp.Z), Vector3.Zero, "cape");
            var pivot = new Node3D { Name = s > 0 ? "WingL" : "WingR" }; pivot.SetMeta("kc", true); h.AddChild(pivot);
            if (s > 0) WingL = pivot; else WingR = pivot;
            var wing = scene.Instantiate<Node3D>(); wing.Scale = new Vector3(s * span, span, span); pivot.AddChild(wing);   // -X scale = the right wing
            foreach (var n in wing.FindChildren("*", "MeshInstance3D", true, false))
                if (n is MeshInstance3D mi && mi.Mesh != null)
                    for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++)
                    {
                        string mn = mi.Mesh.SurfaceGetMaterial(i)?.ResourceName ?? "";
                        mi.SetSurfaceOverrideMaterial(i, mn.Contains("WingEdge") ? em : fm);
                    }
        }
        _kwInit = false; KayFlap(0, false);
        return true;
    }

    /// <summary>Chibi wings: folded back along the body at rest (a slow breath), spread and beating in flight; eases between the two.
    /// data/avatar.json kaykit.wings fold / fly = [x, y, z] turn of the left wing root (radians, model axes; the right one mirrored),
    /// beat = beat size, beatRate = beats (radians) per second. False = not chibi wings.</summary>
    bool KayFlap(float t, bool flying)
    {
        if (!(WingL is { } l && IsInstanceValid(l) && l.HasMeta("kc")) && !(WingR is { } r && IsInstanceValid(r) && r.HasMeta("kc"))) return false;
        JsonElement kw = KayCfg is { } kc && kc.TryGetProperty("wings", out var w0) && w0.ValueKind == JsonValueKind.Object ? w0 : default;
        bool has = kw.ValueKind == JsonValueKind.Object;
        Vector3 fold = has ? V(kw, "fold", KwFold) : KwFold, fly = has ? V(kw, "fly", KwFly) : KwFly;
        float beat = has ? JsonUtil.F(kw, "beat", .5f) : .5f, rate = has ? JsonUtil.F(kw, "beatRate", 7f) : 7f;
        var want = flying ? fly + new Vector3(0, 0, Mathf.Sin(t * rate) * beat) : fold + new Vector3(Mathf.Sin(t * 1.3f) * .02f, 0, Mathf.Sin(t * 1.3f) * .03f);
        ulong now = Time.GetTicksMsec(); float dt = _kwInit ? Mathf.Clamp((now - _kwMs) / 1000f, 0, .1f) : 1f; _kwMs = now;
        float k = _kwInit ? 1f - Mathf.Exp(-(flying ? 14f : 6f) * dt) : 1f; _kwInit = true;
        _kwX = Mathf.Lerp(_kwX, want.X, k); _kwY = Mathf.Lerp(_kwY, want.Y, k); _kwZ = Mathf.Lerp(_kwZ, want.Z, k);
        // the left wing (+X) sweeps back with +Y and drops with -Z; the right one (-X, mirrored) with the signs of Y and Z flipped
        if (WingL is { } wl && IsInstanceValid(wl)) wl.Rotation = new Vector3(_kwX, _kwY, _kwZ);
        if (WingR is { } wr && IsInstanceValid(wr)) wr.Rotation = new Vector3(_kwX, -_kwY, -_kwZ);
        return true;
    }

    // ---------------------------------------------------------------- chibi gear (tools/kaykit/kc_gear.py, data/kc_gear.json)
    static JsonDocument? _gearDoc;
    static JsonElement? GearCfg
    {
        get
        {
            if (_gearDoc == null && FileAccess.FileExists("res://data/kc_gear.json")) _gearDoc = JsonUtil.Load("res://data/kc_gear.json");
            return _gearDoc?.RootElement;
        }
    }
    /// <summary>World Lab / dev: read data/kc_gear.json again.</summary>
    public static void ResetGearCfg() { _gearDoc = null; _partTpl.Clear(); }

    readonly Dictionary<string, (string path, List<MeshInstance3D> meshes)> _kcGear = new();
    bool _kc;   // a chibi hero (has the female hair part): takes race parts and chibi gear

    /// <summary>A stable hash of a name (string.GetHashCode differs per run).</summary>
    static uint NameHash(string s) { uint h = 2166136261; foreach (char c in s) { h ^= c; h *= 16777619; } return h; }

    /// <summary>The gear piece (.glb path) and hideHair for an item in a slot: the first rule (in file order: class sets, then specific
    /// words, then '' = anything) with a word found in the item name gives the variants, one picked by the item name. Null = no piece.</summary>
    static (string path, bool hideHair)? GearPiece(string slot, Item it)
    {
        if (GearCfg is not { } g || !g.TryGetProperty("slots", out var sl) || !sl.TryGetProperty(slot, out var rules)) return null;
        string name = it.Name; JsonElement? best = null;
        foreach (var r in rules.EnumerateArray())
        {
            foreach (var w in L(r, "match"))
                if (w == "" || name.Contains(w, StringComparison.OrdinalIgnoreCase)) { best = r; break; }
            if (best != null) break;
        }
        if (best is not { } b || !b.TryGetProperty("variants", out var vs) || vs.GetArrayLength() == 0) return null;
        string v = vs[(int)(NameHash(name) % (uint)vs.GetArrayLength())].GetString() ?? "";
        bool hide = b.TryGetProperty("hideHair", out var hh) && hh.ValueKind == JsonValueKind.True;
        return (S(g, "folder", "res://assets/models/char/gear/") + v, hide);
    }

    /// <summary>Puts the worn items' chibi gear pieces on this skeleton (their meshes are skinned to the same bones), removing the
    /// pieces of slots that changed. A prefix word in the item name (kc_gear.json prefixTint) tints the piece. True = hide the hair.</summary>
    bool DressKayGear(Func<string, Item?> eq)
    {
        bool hideHair = false;
        foreach (var slot in new[] { "armor", "head", "hands", "feet", "cape" })
        {
            var it = eq(slot);
            if (slot == "cape" && it != null && it.Wings) it = null;   // Golden Wings: the wings are drawn instead
            var piece = it != null ? GearPiece(slot, it) : null;
            string path = piece?.path ?? "";
            if (piece is { hideHair: true }) hideHair = true;
            string key = path + "|" + (it?.Name ?? "");
            if (_kcGear.TryGetValue(slot, out var cur))
            {
                if (cur.path == key && cur.meshes.TrueForAll(m => IsInstanceValid(m) && m.GetParent() == _sk)) continue;
                foreach (var mi in cur.meshes) if (IsInstanceValid(mi)) { _kkHead.Remove(mi); mi.QueueFree(); }
                _kcGear.Remove(slot);
            }
            if (path == "" || !ResourceLoader.Exists(path)) continue;
            Color? tint = null;
            if (GearCfg is { } g && g.TryGetProperty("prefixTint", out var pt) && pt.ValueKind == JsonValueKind.Object)
                foreach (var p in pt.EnumerateObject())
                    if (it!.Name.Contains(p.Name, StringComparison.OrdinalIgnoreCase)) { try { tint = Color.FromHtml(p.Value.GetString() ?? ""); } catch { } break; }
            var list = new List<MeshInstance3D>();
            // the piece's meshes read once per file (PartsOf), new nodes made from them: no instancing of the .glb for every dressing
            foreach (var pt0 in PartsOf(path))
            {
                var mi = AddPartTpl(pt0); list.Add(mi);
                if (slot == "head") _kkHead.Add(mi);
                if (tint is { } t)   // shared tinted copies (MatCache), one per (material, tint) for every wearer
                    for (int s = 0; s < (mi.Mesh?.GetSurfaceCount() ?? 0); s++)
                        if (mi.GetActiveMaterial(s) is BaseMaterial3D bm) mi.SetSurfaceOverrideMaterial(s, MatCache.Tinted(bm, t));
            }
            if (slot == "cape") foreach (var mi in list) CapeRig(mi);   // gear capes swing clear of the legs too (AvatarCape.cs)
            _kcGear[slot] = (key, list);
        }
        return hideHair;
    }
}

/// <summary>
/// World Lab body parts (data/avatar.json kaykit.chibi arms / hands / feet): scales the upper arms (the whole arm grows), the hands and
/// the feet of a KayKit body after the animation. The clips never key bone scale, so these are free.
/// </summary>
public partial class KayLimbs : SkeletonModifier3D
{
    public float Arms = 1f, Hands = 1f, Feet = 1f;
    readonly List<(int bone, float s)> _bones = new(); bool _init;
    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null) return;
        if (!_init)
        {
            _init = true;
            void A(string n, float s) { int i = sk.FindBone(n); if (i >= 0 && Mathf.Abs(s - 1f) > .005f) _bones.Add((i, s)); }
            A("upperarm_l", Arms); A("upperarm_r", Arms); A("hand_l", Hands); A("hand_r", Hands); A("foot_l", Feet); A("foot_r", Feet);
        }
        foreach (var (bone, s) in _bones) sk.SetBonePoseScale(bone, Vector3.One * s);
    }
}

/// <summary>
/// Bright chibi toy look: shortens the torso of a KayKit body after the animation (the clips only rotate these bones, so their
/// positions are free): spine_01 .. neck_01 sit Torso times as far from their parents, so the chest, arms and head come down together.
/// </summary>
public partial class KayTorso : SkeletonModifier3D
{
    public float Torso = 1f;
    readonly List<(int bone, Vector3 rest)> _bones = new(); bool _init;
    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton(); if (sk == null) return;
        if (!_init)
        {
            _init = true;
            foreach (var n in new[] { "spine_01", "spine_02", "spine_03", "neck_01" }) { int i = sk.FindBone(n); if (i >= 0) _bones.Add((i, sk.GetBoneRest(i).Origin)); }
        }
        foreach (var (bone, rest) in _bones) sk.SetBonePosePosition(bone, rest * Torso);
    }
}
