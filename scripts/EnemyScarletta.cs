using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// Scarletta, The Rotting Blade: the raid boss of the Rotting Hollow (DungeonLair.cs), fought solo or by a party.
/// A giant woman in golden armour with long flowing hair and a single angel wing, wielding an enormous katana.
///  - She reads the challengers when they first come near (Assess): her health comes from every hero's level and weapon,
///    her blows from their health and armour, her armour and magic resist lean toward the damage they deal, and she
///    favours the moves that punish their make-up (whirls against crowds of melee, gap-closers against archers and casters,
///    and she hunts healers).
///  - Several health bars (more with more challengers).
///  - She walks slowly, judging; then strikes suddenly with long, sweeping, flowing attacks; she closes gaps in a blink.
///  - The Bloom: at 75%, 50% and 25% health she plants her blade and a rot flower grows: deal enough damage before it opens,
///    or a wave of rot poisons everyone, herself too, and poison heals her.
/// Owner-side brain (the party's dungeon owner runs her); friends see her moves through the snapshot (ScarNetRead).
/// Numbers: data/tuning.json "game.raid".
/// </summary>
public partial class Enemy
{
    public bool Scarletta => Type == "scarletta";
    enum SM { Sleep, Judge, Sweep, Flurry, Whirl, Lunge, Ascend, Bloom, Wave, Broken, Recover, Feint, Verdict, Poise, Grab }
    // Feint: a sweep that stops short, then a sudden real cut. Verdict: a very long overhead wind-up that keeps turning to you, then a
    // crushing line. Poise: she holds a thrust, tracking, then lunges at where you are. Grab: a blink behind you and her grip.
    float _grabCd = 12f; Node3D? _grabVictim; float _grabBaseY;
    SM _sm = SM.Sleep, _smLast = SM.Sleep; float _smT, _smWind, _smDur, _smThink; int _smHit, _smHitN; bool _smDone, _assessed;
    Node3D? _smTgt; Vector3 _smTo, _smFrom; float _smYaw0;
    int _bloomIdx; float _bloomNeed = 1, _bloomDone, _bloomLeft; MeshInstance3D? _bloomMesh; float _waveR; readonly HashSet<Node3D> _waveHit = new();
    float _sDk = 10, _wMelee, _wRanged, _wMagic; int _heroes = 1; bool _healers;
    ShaderMaterial? _goldMat; SwordTrail? _sTrail; readonly List<Node3D> _hair = new();
    /// <summary>Health bars shown for her (her health is split evenly between them).</summary>
    public int HpBars = 1;
    /// <summary>For the HUD: the Bloom's remaining damage share (0..1) and seconds left; -1 when none.</summary>
    public float BloomFrac => Scarletta && _sm == SM.Bloom ? Mathf.Clamp(1 - _bloomDone / Mathf.Max(1, _bloomNeed), 0, 1) : -1;
    public float BloomLeft => _bloomLeft;
    public bool ScarBroken => _sm == SM.Broken;
    public string ScarMove => _sm.ToString();
    static readonly float[] BloomAt = { .75f, .5f, .25f };

    static float RT(string k, float d) => Tune.F("raid." + k, d);
    int ScarPhase => Hp > MaxHp * .66f ? 1 : Hp > MaxHp * .33f ? 2 : 3;
    float SQ => ScarPhase == 1 ? 1f : ScarPhase == 2 ? .88f : .78f;

    // ------------------------------------------------------------------ body
    void BuildScarletta()
    {
        Def = Def.Clone();   // her defences are rewritten per fight (Assess)
        var gold = new Color(1f, .78f, .34f);
        var ap = new Appearance { Female = true, Skin = new Color(.93f, .8f, .72f), Hair = new Color(.62f, .05f, .07f), GlowEyes = true, Eyes = new Color(.6f, 1f, .4f) };   // deep red hair
        _av = new Avatar { Name = "Avatar", Scale = Vector3.One * _scale, KayRole = "foe:scarletta" }; _body.AddChild(_av); _av.Build(ap, "scarletta");   // KayKit: data/avatar.json kaykit.enemies.scarletta
        var outfit = new Dictionary<string, Item?> { ["armor"] = new Item { Name = "Scarletta Plate", Slot = "armor" }, ["hands"] = new Item { Name = "Gauntlets", Slot = "hands" }, ["feet"] = new Item { Name = "Greaves", Slot = "feet" } };
        _av.Dress(s => outfit.GetValueOrDefault(s), "none", gold, gold);
        ScarGothic(ap);
        // gold over everything: a bright rim and a warm sheen; rot-green when she gathers a heavy blow
        _goldMat = new ShaderMaterial { Shader = new Shader { Code = @"shader_type spatial;
render_mode blend_add, depth_draw_never, unshaded, cull_back, shadows_disabled;
uniform vec4 rim : source_color = vec4(1.0, .8, .35, 1.0);
uniform vec4 rot : source_color = vec4(.45, 1.0, .25, 1.0);
uniform float glow = 0.0;
void fragment() {
	float f = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 2.5);
	ALBEDO = mix(rim.rgb * (.015 + .3 * f), rot.rgb * (.3 + .9 * f), glow);
}" } };
        void Over(Node n) { foreach (var c in n.GetChildren()) { if (c is GeometryInstance3D g && (g.MaterialOverlay == null || g.MaterialOverlay == CharRim.Mat)) g.MaterialOverlay = _goldMat; Over(c); } }
        Over(_av);
        _av.SetHair("TR_Hair_Female_flowing.glb", ap.Hair);   // after the gold overlay: the hair stays red
        // the blade: an enormous katana with a slight curve and a rot-green edge
        var hold = _av.HandSocket("sword");
        if (ScarKatana(hold) is { } tipAt)
        {   // gothic realism: the long katana model (assets/models/kit/weapons/katana_long.glb)
            var kb = new Node3D { Position = new Vector3(0, 0, tipAt * .3f) }; var kt = new Node3D { Position = new Vector3(0, 0, tipAt) }; hold.AddChild(kb); hold.AddChild(kt);
            _sTrail = new SwordTrail { Col = new Color(.75f, 1f, .45f), Life = .35f }; AddChild(_sTrail); _sTrail.Base = kb; _sTrail.Tip = kt;
        }
        else BoxKatana(hold, gold);
        // a single angel wing on her back
        _av.AddWings(new Color(.97f, .96f, .92f), gold, left: false, right: true, span: 1.45f, glow: .25f);
        if (!_av.IsKay) ScarHair();   // the strand hair is fitted to the realistic head (a KayKit head has its own)
        AddChild(new GpuParticles3D { Position = new Vector3(0, 2.5f, 0), Amount = 40, Lifetime = 2.5f, ProcessMaterial = RotMotes(), DrawPass1 = new SphereMesh { Radius = .06f, Height = .12f, RadialSegments = 6, Rings = 3, Material = MatCache.Get("scar.mote", () => new StandardMaterial3D { AlbedoColor = new Color(.6f, 1f, .4f), EmissionEnabled = true, Emission = new Color(.5f, 1f, .3f), EmissionEnergyMultiplier = 2f, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded }) } });
        AddChild(new OmniLight3D { LightColor = new Color(1f, .82f, .45f), OmniRange = 10f, LightEnergy = 1.2f, Position = new Vector3(0, 4f, 0), ShadowEnabled = false });
        _av.Play("idleArmed");
    }

    static ParticleProcessMaterial RotMotes() => MatCache.Get("scar.motesPm", () => new ParticleProcessMaterial { EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere, EmissionSphereRadius = 2.5f, Direction = Vector3.Up, Spread = 60, InitialVelocityMin = .2f, InitialVelocityMax = .8f, Gravity = new Vector3(0, .3f, 0), ScaleMin = .5f, ScaleMax = 1.4f });

    /// <summary>
    /// Gothic realism look (realistic body): long flowing deep-red hair, the plate turned to polished gold and the robe to crimson,
    /// gold gauntlets and greaves. Works on the materials the Avatar made from the TR garments.
    /// </summary>
    void ScarGothic(Appearance ap)
    {
        var goldSrc = GothicMats.For("G_Metal_Brass"); var crimson = GothicMats.For("G_Cloth");
        if (_av == null) return;
        foreach (var n in _av.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (n is not MeshInstance3D mi || mi.Mesh == null) continue;
            if (mi.Skin == null) continue;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                var cur = mi.GetSurfaceOverrideMaterial(s) as BaseMaterial3D; string nm = cur?.ResourceName ?? mi.Mesh.SurfaceGetMaterial(s)?.ResourceName ?? "";
                BaseMaterial3D? src = nm.StartsWith("G_Metal") || nm.StartsWith("G_Leather") ? goldSrc : nm.StartsWith("G_Cloth") ? crimson : null;
                if (src == null) continue;
                bool isGold = src == goldSrc;
                var d = MatCache.Variant(src, "scar.gothic", x =>   // shared (MatCache): one gold, one crimson
                {
                    x.Uv1Triplanar = false; x.Uv1Scale = new Vector3(6, 6, 1); x.VertexColorUseAsAlbedo = false;
                    if (isGold) { x.AlbedoColor = new Color(1f, .82f, .5f); x.Roughness = .32f; x.Metallic = 1f; }
                    else x.AlbedoColor = new Color(.42f, .05f, .06f);
                });
                mi.SetSurfaceOverrideMaterial(s, d);
            }
        }
    }

    /// <summary>The long katana model in her hand; returns the tip's distance along the blade, or null if the model is missing.</summary>
    float? ScarKatana(Node3D hold)
    {
        const string path = "res://assets/models/kit/weapons/katana_long.glb";
        if (!ResourceLoader.Exists(path)) return null;
        var k = KayKitWeapons.Make("katana_long") ?? GD.Load<PackedScene>(path).Instantiate<Node3D>();   // KayKit stand-in, same layout and length (weapons.json kaykit)
        float L = RT("bladeLength", 2.4f), sc = (L + .3f) / 2.59f;   // the model's tip is 2.59 m from the grip
        k.Rotation = new Vector3(-Mathf.Pi / 2, 0, 0); k.Scale = Vector3.One * sc; hold.AddChild(k);
        var rot = MatCache.Get("scar.rotEdge", () => new StandardMaterial3D { AlbedoColor = new Color(.55f, 1f, .4f), Metallic = .6f, Roughness = .25f, EmissionEnabled = true, Emission = new Color(.45f, 1f, .3f), EmissionEnergyMultiplier = 2.2f });
        foreach (var n in k.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D mi && mi.Mesh != null)
                for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                    if ((mi.Mesh.SurfaceGetMaterial(s)?.ResourceName ?? "").Contains("Edge")) mi.SetSurfaceOverrideMaterial(s, rot);
        return 2.59f * sc;
    }

    void BoxKatana(Node3D hold, Color gold)
    {
        var steel = MatCache.Get("scar.steel", () => new StandardMaterial3D { AlbedoColor = new Color(.86f, .88f, .9f), Metallic = .95f, Roughness = .18f });   // shared (MatCache)
        var edge = MatCache.Get("scar.edge", () => new StandardMaterial3D { AlbedoColor = new Color(.5f, 1f, .35f), EmissionEnabled = true, Emission = new Color(.45f, 1f, .3f), EmissionEnergyMultiplier = 2.2f });
        var wrap = MatCache.Get("scar.wrap", () => new StandardMaterial3D { AlbedoColor = new Color(.35f, .08f, .12f), Roughness = .8f }); var guard = MatCache.Get("scar.guard|" + MatCache.Hex(gold), () => new StandardMaterial3D { AlbedoColor = gold, Metallic = .9f, Roughness = .3f });
        hold.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.045f, .045f, .42f) }, MaterialOverride = wrap, Position = new Vector3(0, 0, .08f) });
        hold.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .09f, BottomRadius = .09f, Height = .03f, RadialSegments = 12 }, MaterialOverride = guard, Position = new Vector3(0, 0, .3f), Rotation = new Vector3(Mathf.Pi / 2, 0, 0) });
        float L = RT("bladeLength", 2.4f); int segs = 6; var at = new Vector3(0, 0, .32f); float bend = 0;
        for (int i = 0; i < segs; i++)
        {
            float sl = L / segs; bend += .022f; var d = new Vector3(0, Mathf.Sin(bend), Mathf.Cos(bend));
            var seg = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.018f, .075f * (1 - i * .06f), sl * 1.02f) }, MaterialOverride = steel, Position = at + d * sl / 2, Rotation = new Vector3(-bend, 0, 0) };
            hold.AddChild(seg); seg.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(.02f, .012f, sl * 1.02f) }, MaterialOverride = edge, Position = new Vector3(0, .04f * (1 - i * .06f), 0) });
            at += d * sl;
        }
        var bb = new Node3D { Position = new Vector3(0, 0, .6f) }; var bt = new Node3D { Position = at }; hold.AddChild(bb); hold.AddChild(bt);
        _sTrail = new SwordTrail { Col = new Color(.75f, 1f, .45f), Life = .35f }; AddChild(_sTrail); _sTrail.Base = bb; _sTrail.Tip = bt;
    }

    /// <summary>
    /// Long, flowing red hair: five locks from the crown and the back of the head down to the backs of her knees, over the
    /// flowing hairstyle. Each lock is a chain of joints, so it ripples as a wave runs down it and streams back when she moves
    /// (HairSway). Gothic realism: the locks are crossed strand cards with the hair strand texture, not capsules.
    /// </summary>
    void ScarHair()
    {
        _av?.ShowHair();   // her plate must not hide it
        var tex = ResourceLoader.Exists("res://assets/textures/gothic/hair_strands.png") ? GD.Load<Texture2D>("res://assets/textures/gothic/hair_strands.png") : null;
        StandardMaterial3D M(Color c, float e) => MatCache.Get("scar.hair|" + MatCache.Hex(c) + "|" + e.ToString("0.##") + (tex != null ? "|t" : ""), () => tex != null   // shared (MatCache)
            ? new StandardMaterial3D { AlbedoTexture = tex, Uv1Scale = new Vector3(.25f, 1, 1), AlbedoColor = c, Roughness = .6f, CullMode = BaseMaterial3D.CullModeEnum.Disabled, Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor, AlphaScissorThreshold = .4f, AlphaAntialiasingMode = BaseMaterial3D.AlphaAntiAliasing.AlphaToCoverage, EmissionEnabled = true, Emission = c * .4f, EmissionEnergyMultiplier = e }
            : new StandardMaterial3D { AlbedoColor = c, Roughness = .55f, CullMode = BaseMaterial3D.CullModeEnum.Disabled, EmissionEnabled = true, Emission = c * .5f, EmissionEnergyMultiplier = e });
        var hairMat = M(new Color(.6f, .05f, .07f), .3f); var tipMat = M(new Color(.78f, .14f, .1f), .4f);
        const int Segs = HairSegs; float[] xs = { -.1f, -.05f, 0f, .05f, .1f };
        for (int s = 0; s < xs.Length; s++)
        {
            float x = xs[s], fan = x * 60f;   // the outer strands fall a little to the sides, over the shoulders
            Node3D parent = _av.Socket("Head", new Vector3(x, .06f - Mathf.Abs(x) * .3f, -.1f), new Vector3(18, 0, fan), "hair");
            for (int i = 0; i < Segs; i++)
            {
                float k = i / (float)(Segs - 1), w = Mathf.Lerp(.16f, .08f, k * k) * (s == 2 ? 1.15f : 1f), len = .1f;   // 12 x 0.1 = from the crown to the backs of her knees
                var seg = new Node3D { Name = "Hair" + i, Position = i == 0 ? Vector3.Zero : new Vector3(0, -len, 0) }; parent.AddChild(seg);
                var mat = i >= Segs - 3 ? tipMat : hairMat;
                for (int c = 0; c < 2; c++)   // two crossed cards give the lock volume from every side
                    seg.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(w, len * 1.3f) }, MaterialOverride = mat, Position = new Vector3(0, -len / 2, 0), Rotation = new Vector3(0, c * Mathf.Pi / 2 + .3f, 0) });
                _hair.Add(seg); parent = seg;
            }
        }
    }
    void ScarTell(float k) => _goldMat?.SetShaderParameter("glow", Mathf.Clamp(k, 0, 1));

    /// <summary>Hair sways with time and leans back when she moves fast.</summary>
    const int HairSegs = 12;
    float _hairYawPrev, _hairSpin; Vector3 _hairPosPrev;
    /// <summary>The hair flows: a slow wave runs down every strand, it streams back as she moves (or rises), and swings out when she turns.</summary>
    void HairSway(float dt)
    {
        if (_hair.Count == 0 || dt <= 0) return;
        var vel = (GlobalPosition - _hairPosPrev) / dt; _hairPosPrev = GlobalPosition;
        float sp = Mathf.Min(new Vector2(vel.X, vel.Z).Length(), 40f), rise = Mathf.Clamp(vel.Y / 10f, -1, 1), t = Game.PlayTime;
        float turn = Mathf.Wrap(_yaw - _hairYawPrev, -Mathf.Pi, Mathf.Pi) / dt; _hairYawPrev = _yaw;
        _hairSpin = Mathf.Lerp(_hairSpin, Mathf.Clamp(turn * .08f, -.6f, .6f), 1f - Mathf.Exp(-4f * dt));
        float stream = Mathf.Clamp(sp / 14f, 0, 1) * .55f + Mathf.Max(0, -rise) * .3f;   // streaming back (and up, when she drops)
        for (int i = 0; i < _hair.Count; i++)
        {
            int k = i % HairSegs, s = i / HairSegs; float along = (k + 1) / (float)HairSegs;
            float wave = Mathf.Sin(t * 1.7f - k * .55f + s * 1.3f) * (.05f + .05f * along) * (1 + stream);
            _hair[i].Rotation = new Vector3(stream * along * .5f / HairSegs * 4f + wave, 0, -_hairSpin * along * .35f + Mathf.Sin(t * 1.15f - k * .4f + s) * .035f);
        }
    }

    // ------------------------------------------------------------------ reading the challengers
    IEnumerable<Node3D> Challengers()
    {
        if (Dungeon.Shared) { foreach (var h in Net.DungeonHeroes()) yield return h; yield break; }
        var p = Player.Instance; if (p != null && !p.Dead) yield return p;
    }
    /// <summary>Called when the challengers first come near: health, damage, defences and tactics from who they are.</summary>
    void Assess()
    {
        _assessed = true; var D = Game.D;
        var heroes = new List<(int lvl, float hp, float wpn, string cls, string wt, float def)>();
        foreach (var h in Challengers())
        {
            if (h is Player) heroes.Add((D.Level, D.MaxHp(), D.WpnDmg(), D.Class, D.WType(), D.Defense()));
            else if (h is RemoteHero rh && Net.I?.Players.GetValueOrDefault(rh.Peer) is { } pi)
                heroes.Add((pi.Level, pi.MaxHp, (pi.Eq.GetValueOrDefault("weapon")?.Dmg ?? 0) + pi.Level * 2.5f * DamageMath.Scale, pi.Class, pi.Eq.GetValueOrDefault("weapon")?.Wt ?? "sword", D.Defense()));
        }
        if (heroes.Count == 0) heroes.Add((D.Level, D.MaxHp(), D.WpnDmg(), D.Class, D.WType(), D.Defense()));
        _heroes = heroes.Count;
        float hp = 0, hpSum = 0, lvlSum = 0; _wMelee = _wRanged = _wMagic = 0; _healers = false;
        foreach (var (lvl, mhp, wpn, cls, wt, _) in heroes)
        {
            hp += Mathf.Max(Scaling.EnemyHp(Def.Hp, lvl), Progression.PowerHp(Def.Hp, wpn));
            hpSum += mhp; lvlSum += lvl;
            bool magic = wt == "wand" || wt == "staff", ranged = magic || Weapons.Get(wt).Ranged;
            if (magic) _wMagic++; else if (ranged) _wRanged++; else _wMelee++;
            if (cls == "cleric" || cls == "druid") _healers = true;
        }
        int n = heroes.Count; float avgHp = hpSum / n;
        Level = Mathf.RoundToInt(lvlSum / n) + Progression.DunBoss;
        MaxHp = Hp = hp * RT("hpMul", 1.6f);
        HpBars = Mathf.Clamp((int)RT("barsBase", 3) + n, 2, 9);
        // blows sized to the party's health, against the hero's armour (half credit), like the Shadow Duel
        _sDk = avgHp / Mathf.Sqrt(Mathf.Max(.05f, Progression.ArmorTaken(D.Defense(), Level))) * RT("damageMul", 1f);
        // defences lean toward the damage the party deals
        float physK = (_wMelee + _wRanged) / n, total = Def.Armor + Def.Mr;
        Def.Armor = total * (.25f + .5f * physK); Def.Mr = total * (.25f + .5f * (1 - physK));
        if (_label != null) _label.Text = Def.N + $"  Lv{Level}";
        // what she has learned, in words
        var tells = new List<string> { physK > .6f ? "her gold hardens against blades" : physK < .4f ? "her gold drinks in magic" : "her guard is even" };
        if (_wMelee >= n * .5f) tells.Add("she will sweep those who crowd her");
        if (_wRanged + _wMagic >= n * .5f) tells.Add("no distance will save you");
        Ui.Banner(Def.N, n > 1 ? $"she judges {n} challengers" : "she judges you"); Ui.Note("Scarletta studies you: " + string.Join(", ", tells) + ".", new Color(.8f, 1f, .6f));
        Sfx.Play("roar");
    }

    // ------------------------------------------------------------------ the brain (owner)
    void ScarBegin(SM m, float dur = 0)
    {
        if (m is SM.Sweep or SM.Flurry or SM.Whirl or SM.Lunge or SM.Ascend or SM.Feint or SM.Verdict or SM.Poise or SM.Grab) _smLast = m;
        _sm = m; _smT = 0; _smDur = dur; _smDone = false; _smHit = 0; ScarTell(0); if (_sTrail != null) _sTrail.Emit = false;
        float q = SQ;
        switch (m)
        {
            case SM.Feint: _smWind = .95f * q; break;     // looks exactly like the sweep
            case SM.Verdict: _smWind = 2.4f * q; break;   // a very long wind-up
            case SM.Poise: _smWind = 1.8f * q; break;
            case SM.Grab: _smWind = .5f; _grabCd = RT("grabCooldown", 16f); break;
            case SM.Sweep: _smWind = .95f * q; break;
            case SM.Flurry: _smHitN = 2 + ScarPhase; _smWind = .55f * q; break;
            case SM.Whirl: _smWind = .75f * q; break;
            case SM.Lunge: _smWind = .32f * q; break;
            case SM.Ascend: _smWind = .5f * q; break;
        }
        ScarVisualStart(m);
    }
    /// <summary>What a move looks like as it starts: on every machine (the owner and friends mirroring her).</summary>
    void ScarVisualStart(SM m)
    {
        if (_av == null) return; float q = SQ;
        switch (m)
        {
            case SM.Sweep: case SM.Feint: _av.PlayAttack("bigSwing", .95f * q, true); break;   // a feint starts exactly like a sweep
            case SM.Verdict: _av.PlayAttack("castSlam", 2.4f * q, true); Vfx.Flash(GlobalPosition + Vector3.Up * 8, new Color(.6f, 1f, .4f), 4f, 14f, 2.2f * q); break;
            case SM.Poise: _av.PlayAttack("dashSlash", 1.8f * q + .3f, true); break;
            case SM.Grab:
                Vfx.Sparks(GlobalPosition + Vector3.Up * 3, Vfx.Ramp((0, new Color(1f, .9f, .6f)), (1, new Color(.6f, 1f, .4f, 0))), 40, 6f, .6f, .8f, 0f, true, 180f, null, 2f);
                _av.Play("cast", .05f, .5f, true); break;
            case SM.Flurry: _av.PlayAttack("slashA", .55f * q, true); break;
            case SM.Whirl: _av.PlayAttack("hook", .75f * q + .3f, true); break;
            case SM.Lunge: _av.PlayAttack("dashSlash", .32f * q + .3f, true); Vfx.Flash(GlobalPosition + Vector3.Up * 3, new Color(1f, .85f, .4f), 5f, 10f, .2f); break;
            case SM.Ascend: _av.PlayAttack("castSlam", .5f * q + .8f, true); break;
            case SM.Bloom: _av.Play("channel", .3f); BloomFlower(true); Ui.Banner("The Bloom", "strike her before it opens!"); Sfx.Play("roar"); break;
            case SM.Wave: _av.Play("cast", .1f, 1.2f, true); BloomFlower(false); Vfx.Ring(GlobalPosition + Vector3.Up * .2f, RT("waveReach", 760f), new Color(.5f, 1f, .3f), RT("waveReach", 760f) / RT("waveSpeed", 48f)); Vfx.Flash(GlobalPosition + Vector3.Up * 3, new Color(.5f, 1f, .3f), 8f, 40f, .6f); Ui.Note("The Bloom bursts: rot washes over everyone!", new Color(.6f, 1f, .4f)); break;
            case SM.Broken: _av.Play("sit", .3f); BloomFlower(false); Ui.Banner("The Bloom withers", "she falters: strike now!"); Sfx.Play("block"); break;
            case SM.Sleep: _av.Play("idleArmed"); break;
        }
    }

    void ScarTick(float dt, Vector3 v)
    {
        HairSway(dt);
        _smT += dt; _smThink -= dt;
        // the nearest challenger, or the one she has marked
        float best = float.MaxValue; Node3D? near = null; var all = new List<Node3D>();
        foreach (var h in Challengers()) { all.Add(h); float d = h.GlobalPosition.DistanceSquaredTo(GlobalPosition); if (d < best) { best = d; near = h; } }
        _smTgt = AggroHero ?? near;   // the closest, unless damage, a taunt or her own whim has locked her on someone (EnemyAggro.cs)
        var tgt = _smTgt; float dist = tgt == null ? 999 : Flat(tgt.GlobalPosition - GlobalPosition).Length();
        var toT = tgt == null ? Vector3.Zero : Flat(tgt.GlobalPosition - GlobalPosition); float yawTo = tgt == null ? _yaw : Util.YawTo(toT.X, toT.Z);
        Vector3 move = Vector3.Zero;

        if (_sm == SM.Sleep)
        {
            // she rises when the boss room intro ends (or if someone walks right up to her)
            bool introOver = Dungeon.LairIntroDone && !LairIntro.Active;
            if (near != null && (introOver || Mathf.Sqrt(best) < RT("wakeRange", 26f))) { if (!_assessed) Assess(); CurrentBoss = this; ScarBegin(SM.Judge, 1.5f); }
            Velocity = new Vector3(0, v.Y, 0); MoveAndSlide(); return;
        }
        if (CurrentBoss != this) CurrentBoss = this;
        // the Bloom at 75%, 50% and 25% health (not in the air)
        _grabCd -= dt;
        if (_bloomIdx < BloomAt.Length && Hp <= MaxHp * BloomAt[_bloomIdx] && _sm is not (SM.Ascend or SM.Bloom or SM.Wave or SM.Lunge or SM.Grab or SM.Poise))
        {
            _bloomIdx++; _smFrom = GlobalPosition; _smTo = ArenaCentre();
            _bloomNeed = MaxHp * RT("bloomShare", .09f) * (1 + .1f * (_bloomIdx - 1)); _bloomDone = 0; _bloomLeft = RT("bloomTime", 10f);
            ScarBegin(SM.Bloom);
        }

        switch (_sm)
        {
            case SM.Judge:
            {
                // she walks slowly, sizing you up; inside her reach she circles
                Face(yawTo, 3f, dt);
                if (dist > 9f) move = toT.Normalized() * Def.Spd;
                else move = new Vector3(-toT.Z, 0, toT.X).Normalized() * Def.Spd * .5f;
                if (_smT >= _smDur) ScarDecide(all, dist);
                break;
            }
            case SM.Sweep:
            {
                Face(yawTo, _smT < _smWind * .75f ? 5f : .8f, dt);
                ScarTell(_smT / _smWind > .55f ? (_smT / _smWind - .55f) / .45f : 0);
                if (_sTrail != null) _sTrail.Emit = _smT > _smWind * .7f;
                if (!_smDone && _smT >= _smWind)
                {
                    _smDone = true; Sfx.Play("swing", .5f); Player.Instance?.Rig?.Shake(.25f); SwingArc(RT("sweepReach", 11f), 210f);
                    foreach (var h in all) if (InArcOf(h, RT("sweepReach", 11f), 210f)) ScarHit(h, .34f, 10f);
                }
                if (_smT >= _smWind) _yaw += dt * 2.4f;   // the blade carries her round
                if (_smT >= _smWind + .35f) ScarBegin(SM.Recover, .9f * SQ);
                break;
            }
            case SM.Flurry:
            {
                Face(yawTo, _smT < _smWind * .6f ? 9f : 1.5f, dt);
                if (_sTrail != null) _sTrail.Emit = _smT > _smWind * .5f;
                if (_smT < _smWind && _smT > _smWind * .5f) move = Fwd2 * RT("flurryStep", 7f);   // each slash flows forward
                if (_smT >= _smWind)
                {
                    Sfx.Play("swing", .7f); SwingArc(9f, 150f);
                    foreach (var h in all) if (InArcOf(h, 9f, 150f)) ScarHit(h, .15f, 5f);
                    _smHit++; _yaw += (_smHit % 2 == 0 ? .5f : -.5f);
                    if (_smHit >= _smHitN) { ScarBegin(SM.Recover, .75f * SQ); break; }
                    _smT = 0; _smWind = .34f * SQ;
                    string[] anims = { "backhand", "rising", "slashB", "slashA" };
                    _av?.PlayAttack(anims[_smHit % anims.Length], _smWind, true); NetFlourish = _smHit;
                }
                break;
            }
            case SM.Whirl:
            {
                if (_smT < _smWind) { Face(yawTo, 6f, dt); ScarTell(_smT / _smWind * .7f); break; }
                float k = (_smT - _smWind) / .9f; _yaw += dt * Mathf.Pi * 3f / .9f; if (_sTrail != null) _sTrail.Emit = true;
                if (!_smDone && k >= .45f) { _smDone = true; Sfx.Play("swing", .4f); Vfx.Ring(GlobalPosition + Vector3.Up * .2f, RT("whirlReach", 9.5f), new Color(.8f, 1f, .5f), .35f); foreach (var h in all) if (Flat(h.GlobalPosition - GlobalPosition).Length() < RT("whirlReach", 9.5f)) ScarHit(h, .3f, 14f); }
                if (k >= 1) ScarBegin(SM.Recover, 1f * SQ);
                break;
            }
            case SM.Lunge:
            {
                // she closes the gap in a blink and thrusts: from any distance, she reaches you or carries on past you
                if (_smT < _smWind) { Face(yawTo, 14f, dt); ScarTell(.5f); if (tgt != null) AimDash(tgt, RT("lungeSpeed", 42f), .2f); break; }
                if (_sTrail != null) _sTrail.Emit = true;
                if (!Closing(tgt, RT("lungeSpeed", 42f), _smT - _smWind, dt, ref move)) break;
                if (!_smDone)
                {
                    _smDone = true; Sfx.Play("swing", .8f); SwingArc(6.5f, 100f);
                    foreach (var h in all) if (InArcOf(h, 6.5f, 100f)) ScarHit(h, .26f, 8f);
                    if (ScarPhase >= 2 && GD.Randf() < .4f) { ScarBegin(SM.Flurry); break; }   // straight into a flurry
                    ScarBegin(SM.Recover, .6f * SQ);
                }
                break;
            }
            case SM.Ascend:
            {
                if (_smT < _smWind) { Face(yawTo, 10f, dt); if (tgt != null) _smTo = ClampLair(tgt.GlobalPosition); _smFrom = GlobalPosition; if (_smT + dt >= _smWind) Vfx.GroundMark(_smTo, "circle", 13f, new Color(.5f, 1f, .3f, .85f), .8f, .25f, true); break; }
                float k = Mathf.Clamp((_smT - _smWind) / .8f, 0, 1);
                var p = _smFrom.Lerp(_smTo, k); p.Y = Mathf.Lerp(_smFrom.Y, _smTo.Y, k) + Mathf.Sin(k * Mathf.Pi) * 9f; GlobalPosition = p; Velocity = Vector3.Zero;
                if (k >= 1)
                {
                    GlobalPosition = _smTo; Player.Instance?.Rig?.Shake(.4f); Sfx.Play("roar", .5f);
                    Vfx.Ring(GlobalPosition + Vector3.Up * .1f, 6.5f, new Color(.6f, 1f, .4f), .4f); Fx.Burst(GlobalPosition + Vector3.Up * .3f, new Color(.55f, .8f, .35f), 30, 8f, .7f, .15f, -9f, "dirt");
                    foreach (var h in all) if (Flat(h.GlobalPosition - GlobalPosition).Length() < 6.5f) ScarHit(h, .3f, 12f, poison: 2);
                    ScarBegin(SM.Recover, 1.1f * SQ);
                }
                Rotation = new Vector3(0, _yaw, 0); return;
            }
            case SM.Bloom:
            {
                // she leaps to the centre, plants the blade and the rot flower grows: break it with damage before it opens
                if (_smT < .6f) { var p = _smFrom.Lerp(_smTo, _smT / .6f); p.Y += Mathf.Sin(_smT / .6f * Mathf.Pi) * 5f; GlobalPosition = p; Velocity = Vector3.Zero; Rotation = new Vector3(0, _yaw, 0); return; }
                _bloomLeft = Mathf.Max(0, _bloomLeft - dt); BloomGrow(1 - _bloomLeft / RT("bloomTime", 10f)); ScarTell(.4f + .6f * (1 - _bloomLeft / RT("bloomTime", 10f)));
                if (_bloomDone >= _bloomNeed) { ScarBegin(SM.Broken, RT("brokenTime", 5f)); Fx.Burst(GlobalPosition + Vector3.Up * 2, new Color(1f, .85f, .4f), 40, 8f, .8f, .12f); }
                else if (_bloomLeft <= 0) { _waveR = 0; _waveHit.Clear(); ScarBegin(SM.Wave); RotSelf(); }
                break;
            }
            case SM.Wave:
            {
                // the rot wave rolls out across the chamber: everyone it passes is poisoned (and so is she, which heals her)
                _waveR += RT("waveSpeed", 48f) * dt;   // it crosses the whole chamber: nowhere is out of its reach
                foreach (var h in all) if (!_waveHit.Contains(h) && Flat(h.GlobalPosition - GlobalPosition).Length() <= _waveR) { _waveHit.Add(h); ScarHit(h, .08f, 6f, noBlock: true, poison: RT("wavePoison", 5)); }
                if (_waveR > RT("waveReach", 760f) || _waveHit.Count >= all.Count) ScarBegin(SM.Recover, .8f);
                break;
            }
            case SM.Feint:
            {
                // it looks exactly like her sweep... she stops short, holds a heartbeat, then cuts for real (punishing the early roll)
                if (!_smDone)
                {
                    Face(yawTo, 5f, dt); ScarTell(_smT / _smWind > .4f ? (_smT / _smWind - .4f) : 0);
                    if (_smT >= _smWind * .62f) { _smDone = true; _smT = 0; _av?.Play("idleArmed", .08f); }
                    break;
                }
                if (_smHit == 0 && _smT >= RT("feintPause", .32f)) { _smHit = 1; _smT = 0; _av?.PlayAttack("backhand", .22f, true); NetFlourish++; }
                if (_smHit == 1)
                {
                    Face(yawTo, 12f, dt); if (_sTrail != null) _sTrail.Emit = true;
                    if (_smT >= .22f) { Sfx.Play("swing", .6f); SwingArc(10f, 170f); foreach (var h in all) if (InArcOf(h, 10f, 170f)) ScarHit(h, .3f, 9f); ScarBegin(SM.Recover, .8f * SQ); }
                }
                break;
            }
            case SM.Verdict:
            {
                // a very long overhead wind-up that keeps turning to follow you until the last moment, then a crushing line
                float k = _smT / _smWind; Face(yawTo, k < .93f ? 4.5f : .2f, dt); ScarTell(k);
                if (k > .4f && (int)(_smT * 5) != (int)((_smT - dt) * 5)) Fx.Burst(GlobalPosition + Vector3.Up * 11f + Fwd2 * 2f, new Color(.6f, 1f, .4f), 6, 2f, .5f, .12f);
                if (!_smDone && _smT >= _smWind)
                {
                    _smDone = true; Player.Instance?.Rig?.Shake(.5f); Sfx.Play("roar", .6f);
                    float len = RT("verdictLength", 28f), wid = RT("verdictWidth", 5f); var fw = Fwd2;
                    for (int i = 0; i <= 7; i++) Vfx.Ring(GlobalPosition + fw * (i * len / 7f) + Vector3.Up * .1f, wid, new Color(.6f, 1f, .4f), .35f + i * .04f);
                    Vfx.GroundMark(GlobalPosition + fw * len * .5f, "scorch", len, new Color(.15f, .2f, .1f, .8f), 3f, 2f);
                    foreach (var h in all) { var rel = Flat(h.GlobalPosition - GlobalPosition); float along = rel.Dot(fw); if (along > -2f && along < len && (rel - fw * along).Length() < wid) ScarHit(h, .48f, 14f); }
                }
                if (_smT >= _smWind + .5f) ScarBegin(SM.Recover, 1.3f * SQ);
                break;
            }
            case SM.Poise:
            {
                // she holds a thrust, turning with you... then lunges at where you are now, still homing for its first moment
                if (_smT < _smWind) { Face(yawTo, 6f, dt); ScarTell(_smT / _smWind * .8f); if (tgt != null) AimDash(tgt, RT("poiseSpeed", 55f), 0f); break; }
                float dashT = _smT - _smWind; if (_sTrail != null) _sTrail.Emit = true;
                if (tgt != null && dashT < .2f) AimDash(tgt, RT("poiseSpeed", 55f), 0f);   // still homing for its first moment
                if (!Closing(tgt, RT("poiseSpeed", 55f), dashT, dt, ref move)) break;
                if (!_smDone) { _smDone = true; Sfx.Play("swing", .8f); SwingArc(7f, 90f); foreach (var h in all) if (InArcOf(h, 7f, 90f)) ScarHit(h, .34f, 10f); ScarBegin(SM.Recover, .7f * SQ); }
                break;
            }
            case SM.Grab:
            {
                if (_smHit == 0)
                {
                    // the blink: gone in a flash of gold, and standing right behind her target
                    if (tgt == null) { ScarBegin(SM.Recover, .5f); break; }
                    _grabVictim = tgt; var away = Flat(tgt.GlobalPosition - GlobalPosition); away = away.LengthSquared() > .01f ? away.Normalized() : Fwd2;
                    Vfx.Flash(GlobalPosition + Vector3.Up * 3, new Color(1f, .85f, .45f), 6f, 14f, .3f);
                    GlobalPosition = new Vector3(tgt.GlobalPosition.X + away.X * 3.2f, GlobalPosition.Y, tgt.GlobalPosition.Z + away.Z * 3.2f);
                    var back = Flat(tgt.GlobalPosition - GlobalPosition); _yaw = Util.YawTo(back.X, back.Z); Rotation = new Vector3(0, _yaw, 0);
                    Vfx.Flash(GlobalPosition + Vector3.Up * 3, new Color(1f, .85f, .45f), 6f, 14f, .3f); Sfx.Play("zap", .6f);
                    _smHit = 1; _smT = 0; break;
                }
                if (_smHit == 1)
                {
                    // her reach: a heartbeat to get away from her hand
                    var gv = _grabVictim; if (gv != null && IsInstanceValid(gv)) { var d2 = Flat(gv.GlobalPosition - GlobalPosition); Face(Util.YawTo(d2.X, d2.Z), 10f, dt); }
                    ScarTell(_smT / .45f);
                    if (_smT < RT("grabReachTime", .45f)) break;
                    bool got = gv != null && IsInstanceValid(gv) && gv is IDamageable { Dead: false } && Flat(gv.GlobalPosition - GlobalPosition).Length() < RT("grabReach", 5f) && !(gv is Player { Rolling: true } or Player { IFrames: true });   // (any dodge's invincible window: the side step and back hop too)
                    if (!got) { _av?.PlayAttack("hook", .2f, true); _grabVictim = null; ScarBegin(SM.Recover, .9f); break; }   // she grasps at air
                    _smHit = 2; _smT = 0; _grabBaseY = GlobalPosition.Y;
                    if (gv is Player lp) lp.StartGrab(this); else if (gv is RemoteHero rh) Net.I?.SendScarGrab(rh.Peer, NetIdx);
                    _av?.Play("cast", .1f, 1f, true);
                    break;
                }
                // in her grip: she rises, tosses them up, raises her blade to catch them, then comes back down
                float g = _smT, top = RT("grabHeight", 12f);
                float y = g < 1f ? Mathf.SmoothStep(0, 1, g) * top : g < 2.6f ? top : Mathf.Lerp(top, 0, Mathf.Clamp((g - 2.6f) / .6f, 0, 1));
                GlobalPosition = new Vector3(GlobalPosition.X, _grabBaseY + y, GlobalPosition.Z); Velocity = Vector3.Zero;
                if (g >= 1f && g - dt < 1f) _av?.PlayAttack("castSlam", .4f, true);      // the toss
                if (g >= 1.45f && g - dt < 1.45f) _av?.PlayAttack("rising", .4f, true);  // the blade raised to catch them
                if (!_smDone && g >= 1.9f)
                {
                    _smDone = true; var v3 = _grabVictim;
                    if (v3 != null && IsInstanceValid(v3)) ScarHit(v3, RT("impale", .9f), 0f, noBlock: true);   // impaled: extreme damage
                    Sfx.Play("hit"); Player.Instance?.Rig?.Shake(.4f);
                }
                if (g >= 3.2f) { GlobalPosition = new Vector3(GlobalPosition.X, _grabBaseY, GlobalPosition.Z); _grabVictim = null; ScarBegin(SM.Recover, 1.2f); }
                Rotation = new Vector3(0, _yaw, 0); ScarAnimate(); return;   // no physics while airborne
            }
            case SM.Broken:
                if (_smT >= _smDur) { ScarBegin(SM.Judge, .6f); }
                break;
            case SM.Recover:
                Face(yawTo, 2f, dt);
                if (_smT >= _smDur) ScarBegin(SM.Judge, (float)GD.RandRange(.9, 2.2) * SQ);
                break;
        }
        float slow = Mathf.Max(.6f, Status.SpeedMul);
        v.X = move.X * slow; v.Z = move.Z * slow; Velocity = v; MoveAndSlide(); Rotation = new Vector3(0, _yaw, 0);
        ScarAnimate();
    }

    /// <summary>Picks the next move from the challengers' make-up, the distance, and what she just did.</summary>
    void ScarDecide(List<Node3D> all, float dist)
    {
        if (all.Count == 0) { ScarBegin(SM.Judge, 1f); return; }   // nobody left standing: she waits
        int crowd = 0; foreach (var h in all) if (Flat(h.GlobalPosition - GlobalPosition).Length() < 8f) crowd++;
        float n = Mathf.Max(1, _heroes), meleeK = _wMelee / n, farK = (_wRanged + _wMagic) / n;
        var w = new List<(SM m, float wt)>
        {
            (SM.Sweep, dist < 11f ? 3f : 0f),
            (SM.Flurry, dist < 9f ? 3f : dist < 14f ? 1f : 0f),
            (SM.Whirl, crowd >= 1 ? 1f + crowd * 1.5f * (1 + meleeK) : 0f),
            (SM.Lunge, dist > 9f ? 4f + 3f * farK : dist > 5f ? 1f : 0f),
            (SM.Ascend, ScarPhase >= 2 && dist > 6f ? 2.5f : 0f),
            (SM.Feint, dist < 11f ? 2f : 0f),
            (SM.Verdict, dist < 24f ? 1.4f : 0f),
            (SM.Poise, dist > 6f && dist < 32f ? 1.8f : 0f),
            (SM.Grab, _grabCd <= 0 && dist < 40f ? RT("grabWeight", 1.6f) : 0f),   // the blink and grab: now and then, never twice in a row
        };
        for (int i = 0; i < w.Count; i++) if (w[i].m == _smLast) w[i] = (w[i].m, w[i].wt * .25f);
        float sum = 0; foreach (var e in w) sum += e.wt;
        if (sum <= .01f) { ScarBegin(SM.Judge, .8f); return; }
        float r = GD.Randf() * sum; foreach (var e in w) { r -= e.wt; if (r <= 0) { ScarBegin(e.m); return; } }
        ScarBegin(SM.Judge, .8f);
    }

    /// <summary>Owner: a hit on her counts toward breaking the Bloom; broken, she takes extra damage.</summary>
    void ScarHitTaken(ref int dmg)
    {
        if (_sm == SM.Broken) dmg = Mathf.RoundToInt(dmg * RT("brokenTaken", 1.25f));
        if (_sm == SM.Bloom && _smT >= .6f) _bloomDone += dmg;
        if (_sm == SM.Sleep) { if (!_assessed) Assess(); ScarBegin(SM.Judge, .5f); }
    }
    /// <summary>The rot wave turns on her too: poison that heals her (see the status tick in Enemy.cs).</summary>
    void RotSelf() { for (int i = 0; i < 5; i++) Status.Add("poison", 2f, .1f, MaxHp * RT("selfPoison", .02f)); }

    void ScarHit(Node3D h, float pct, float knock, bool noBlock = false, float poison = 0)
    {
        if (h is not IDamageable dmg || dmg.Dead) return;
        var hi = OnHit(new HitInfo { Damage = _sDk * pct * (ScarPhase == 3 ? RT("enrage", 1.12f) : 1f), From = GlobalPosition, Knock = knock, Stagger = true, Stun = pct >= .25f ? .45f : 0, NoBlock = noBlock, Attacker = this });
        hi.With("rot", 1);   // every blow leaves Scarlet Rot: 15 s, one stack, renewed by each hit (data/status.json)
        // poison: our own hero gets it directly (the rot reaches you even through a roll); a friend's game applies it from the hit
        if (h is Player p) for (int i = 0; i < (int)poison; i++) p.Statuses.Add("poison", 2f, 0, hi.Damage);
        else for (int i = 0; i < (int)poison; i++) hi.With("poison", 1, 2f, 0);
        dmg.TakeHit(hi);
    }

    // ------------------------------------------------------------------ friends: mirror her from the snapshot
    public int NetFlourish;
    void ScarWrite(List<float> b)
    {
        var p = GlobalPosition; b.Add(p.X); b.Add(p.Y); b.Add(p.Z); b.Add(_yaw); b.Add(Hp);
        b.Add(1000 + (int)_sm + 32 * HpBars);
        b.Add(_sm == SM.Bloom ? 2 * Mathf.Ceil(_bloomLeft) + BloomFrac : NetFlourish);
        b.Add(MaxHp); b.Add(Level); b.Add(Dmg.Mask(Status));
    }
    void ScarRead(float[] f, int k)
    {
        _netPos = new Vector3(f[k], f[k + 1], f[k + 2]); _netYaw = f[k + 3]; Hp = f[k + 4]; MaxHp = Mathf.Max(1, f[k + 7]);
        int lv = (int)f[k + 8]; if (lv > 0 && lv != Level) { Level = lv; if (_label != null) _label.Text = Def.N + $"  Lv{Level}"; }
        Dmg.FromMask(f[k + 9], Status);
        if (!_netHas) { _netHas = true; GlobalPosition = _netPos; _yaw = _netYaw; }
        float st = f[k + 5];
        if (st < 1000) { if ((State)(int)st == State.Dead && !Dead) PuppetDie(); return; }
        int code = (int)st - 1000; var m = (SM)(code % 32); HpBars = Mathf.Max(1, code / 32);
        if (m != SM.Sleep) CurrentBoss = this;
        if (m != _sm) { _sm = m; _smT = 0; ScarVisualStart(m); }
        if (m == SM.Bloom) { float w = f[k + 6]; _bloomLeft = Mathf.Floor(w / 2); float frac = w - 2 * _bloomLeft; _bloomDone = (1 - frac); _bloomNeed = 1; BloomGrow(1 - _bloomLeft / RT("bloomTime", 10f)); }
        else if (m is SM.Flurry or SM.Feint && (int)f[k + 6] != NetFlourish)
        {
            // a flurry's next cut, or the feint's real strike after it stopped short
            NetFlourish = (int)f[k + 6]; string[] anims = { "backhand", "rising", "slashB", "slashA" };
            _av?.PlayAttack(m == SM.Feint ? "backhand" : anims[NetFlourish % anims.Length], m == SM.Feint ? .22f : .34f, true);
        }
    }
    void ScarPuppetTick(float dt)
    {
        _smT += dt; HairSway(dt); if (_sTrail != null) _sTrail.Emit = _sm is SM.Sweep or SM.Flurry or SM.Whirl or SM.Lunge && _smT > .3f;
        ScarTell(_sm == SM.Bloom ? .6f : _sm is SM.Sweep or SM.Whirl ? Mathf.Clamp(_smT, 0, 1) * .6f : 0);
        ScarAnimate();
    }
    void ScarAnimate()
    {
        if (_av == null) return;
        // (2026-12-05: Sleep too, so a remote copy the host moves walks; standing it is the same guard idle; her moves keep the body while Busy)
        if (_sm is SM.Sleep or SM.Judge or SM.Recover && !_av.Busy) _av.Move(new Vector2(Velocity.X, Velocity.Z).Length() / Mathf.Max(.5f, _scale * .6f), true, true, false);
        _av.FlapWings(Game.PlayTime * .25f, false);
    }

    // ------------------------------------------------------------------ gap closers: she never falls short
    Vector3 _dashDir = Vector3.Forward; float _dashMax = 1f;
    /// <summary>Aims a dash at a point a few metres past the target (leading a moving target), with time enough for any distance.</summary>
    void AimDash(Node3D tgt, float speed, float lead)
    {
        var to = tgt.GlobalPosition + Flat(tgt is CharacterBody3D cb ? cb.Velocity : Vector3.Zero) * lead; var dir = Flat(to - GlobalPosition);
        _dashDir = dir.LengthSquared() > .01f ? dir.Normalized() : Fwd2; _smTo = to + _dashDir * RT("dashPast", 4f);
        _dashMax = dir.Length() / Mathf.Max(1f, speed) + .8f;
    }
    /// <summary>One frame of a dash. True once she is beside the target or has gone past the aim point. If something blocks her for too
    /// long she blinks the rest of the way, so a gap closer always arrives.</summary>
    bool Closing(Node3D? tgt, float speed, float dashT, float dt, ref Vector3 move)
    {
        var d = Flat(_smTo - GlobalPosition);
        bool beside = tgt != null && IsInstanceValid(tgt) && Flat(tgt.GlobalPosition - GlobalPosition).Length() < 3.5f;
        bool past = d.Dot(_dashDir) <= 0 || d.Length() < 1.2f;
        if (beside || past) return true;
        if (dashT > _dashMax)
        {
            // held up (a pillar, a wall): blink the rest of the way to just in front of them
            var at = tgt != null && IsInstanceValid(tgt) ? tgt.GlobalPosition - _dashDir * 2.5f : _smTo;
            Vfx.Flash(GlobalPosition + Vector3.Up * 3, new Color(1f, .85f, .45f), 5f, 12f, .25f); GlobalPosition = new Vector3(at.X, GlobalPosition.Y, at.Z);
            Vfx.Flash(GlobalPosition + Vector3.Up * 3, new Color(1f, .85f, .45f), 5f, 12f, .25f); return true;
        }
        move = d.Normalized() * speed; Face(Util.YawTo(d.X, d.Z), 22f, dt);
        return false;
    }

    // ------------------------------------------------------------------ helpers
    static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);
    Vector3 Fwd2 => new(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw));
    bool InArcOf(Node3D h, float reach, float arcDeg)
    {
        var d = Flat(h.GlobalPosition - GlobalPosition); if (d.Length() > reach + .5f) return false;
        return d.Length() < 2f || Mathf.Abs(Util.AngDiff(_yaw, Util.YawTo(d.X, d.Z))) < Mathf.DegToRad(arcDeg / 2);
    }
    /// <summary>The arc of a big swing drawn in rot-gold sparks.</summary>
    void SwingArc(float reach, float arcDeg)
    {
        for (int i = 0; i <= 8; i++)
        {
            float a = _yaw + Mathf.DegToRad(-arcDeg / 2 + arcDeg * i / 8f); var p = GlobalPosition + new Vector3(-Mathf.Sin(a), 0, -Mathf.Cos(a)) * reach * .8f + Vector3.Up * 1.2f;
            Fx.Burst(p, i % 2 == 0 ? new Color(1f, .85f, .4f) : new Color(.55f, 1f, .35f), 5, 3f, .35f, .1f);
        }
    }
    /// <summary>The middle of the great chamber (DungeonLair.LairRooms: centre cell 20, 16).</summary>
    Vector3 ArenaCentre() { var c = Dungeon.BossRoomCentre; return new Vector3(c.X, GlobalPosition.Y, c.Z); }
    Vector3 ClampLair(Vector3 at) { var c = ArenaCentre(); var off = Flat(at - c); if (off.Length() > 480f) off = off.Normalized() * 480f; return new Vector3(c.X + off.X, GlobalPosition.Y, c.Z + off.Z); }
    /// <summary>The boss room intro: she straightens, her wing opens and the blade comes up (every machine plays it on its own copy).</summary>
    public void ScarIntroPose()
    {
        if (!Scarletta || _av == null) return;
        _av.PlayAttack("castSlam", 1.4f, true); ScarTell(.7f); Sfx.Play("roar", .7f);
        Vfx.Flash(GlobalPosition + Vector3.Up * 5, new Color(1f, .85f, .5f), 6f, 30f, .8f); Fx.Burst(GlobalPosition + Vector3.Up * 4, new Color(.6f, 1f, .4f), 40, 6f, 1f, .15f);
    }

    /// <summary>The rot flower around her feet: petals that unfold as the Bloom runs.</summary>
    void BloomFlower(bool on)
    {
        if (!on) { _bloomMesh?.QueueFree(); _bloomMesh = null; return; }
        if (_bloomMesh != null) return;
        _bloomMesh = new MeshInstance3D { Name = "Bloom" }; AddChild(_bloomMesh);
        var petal = MatCache.Get("scar.petal", () => new StandardMaterial3D { AlbedoColor = new Color(.65f, .2f, .45f), EmissionEnabled = true, Emission = new Color(.6f, 1f, .3f), EmissionEnergyMultiplier = .8f, CullMode = BaseMaterial3D.CullModeEnum.Disabled });
        for (int i = 0; i < 10; i++)
        {
            float a = i / 10f * Mathf.Tau; var piv = new Node3D { Rotation = new Vector3(0, a, 0) }; _bloomMesh.AddChild(piv);
            var leaf = new Node3D { Name = "P", Position = new Vector3(0, .1f, -1.2f) }; piv.AddChild(leaf);
            leaf.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 1.2f, Height = .3f, RadialSegments = 10, Rings = 4 }, MaterialOverride = petal, Scale = new Vector3(.7f, 1, 2.2f), Position = new Vector3(0, 0, -1.6f) });
        }
        BloomGrow(0);
    }
    void BloomGrow(float k)
    {
        if (_bloomMesh == null) BloomFlower(true); if (_bloomMesh == null) return;
        _bloomMesh.Scale = Vector3.One * (.4f + 1.4f * k);
        foreach (var c in _bloomMesh.GetChildren()) if (c is Node3D piv && piv.GetChildCount() > 0 && piv.GetChild(0) is Node3D leaf) leaf.Rotation = new Vector3(Mathf.Lerp(1.2f, -.15f, k), 0, 0);
    }
}
