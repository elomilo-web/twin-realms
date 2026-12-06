using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>Data-driven enemy. Melee, ranged, summoning bosses and the dragon. Stats come from data/enemies.json.</summary>
public partial class Enemy : CharacterBody3D, IDamageable
{
    enum State { Sleep, Idle, Chase, Wind, Recover, Stagger, Return, Breath, Dead, Flee, Strike }   // Strike (added last: the numbers go over the network): the blow's live hitbox (EnemyStrike.cs)
    public static Enemy? CurrentBoss;

    public string Type = "wolf";
    public int Level = 1;
    public EnemyDef Def = new();
    public EnemyDef? DefOverride;
    public bool Arena, Summoned, NoLeash, AnyRealm, FromDungeon;
    public List<MobMod>? Mods;                 // dungeon gear tier and upgrades (data/progression.json); applied to a private copy of Def
    public float TierHp = 1f, TierDmg = 1f;    // dungeon tier multipliers (every 5 floors)
    public bool Ambusher;                      // spawned by Threat around our own hero: never networked, hunts only us
    // overworld packs (data/zones.json, Builder.SpawnPack): packmates share a PackId and join each other's fights; the leader has a name prefix
    public int PackId; public bool Leader; public string Prefix = "";
    float _evadeT;                             // leashed and running home: ignores damage for a moment (zones.json rules.evadeTime)
    string ShownName => Prefix + Def.N;
    /// <summary>Overworld notice range: enemies.json aggro x zones.json rules.aggroMul (bosses, wildlife, dungeons and arenas keep theirs).</summary>
    float AggroR => Calm ? 0f : Overworld && !Def.Boss && !Ambusher && Def.Look == "" ? Def.Aggro * Zones.AggroMul : Def.Aggro;
    /// <summary>World Lab (scripts/dev/WorldLab.cs): monsters never notice or chase anyone while this is on.</summary>
    public static bool Calm;
    bool OwLeash => Overworld && !Def.Boss && !Ambusher && !NoLeash;
    int _areaLvl = -1;                         // overworld: the level the area gave this monster (it follows the heroes from there)
    float _xpMul = 1f, _lootBonus; OmniLight3D? _aura;
    bool Overworld => !Arena && !FromDungeon && !Summoned && DefOverride == null;

    /// <summary>
    /// Health and damage for the current level (data/progression.json "scaling"): the level curve, a floor tied to the hero's own power
    /// (so gear never makes monsters trivial), then the multiplayer, play-time threat and dungeon tier multipliers.
    /// Overworld monsters also re-pick their level from the heroes' level. keepRatio keeps a wounded monster's health share.
    /// </summary>
    public void Rescale(bool keepRatio)
    {
        if (DefOverride != null) return;
        if (Overworld) { if (_areaLvl < 0) _areaLvl = Level; Level = Progression.OverworldLevel(_areaLvl, Def.Boss); }
        var D = Game.D; float hp = Scaling.EnemyHp(Def.Hp, Level), dmg = Scaling.EnemyDmg(Def.Dmg, Level);
        if (Player.Instance != null)
        {
            hp = Mathf.Max(hp, Progression.PowerHp(Def.Hp, D.WpnDmg()));
            dmg = Mathf.Max(dmg, Progression.PowerDmg(Def.Dmg, D.MaxHp(), Progression.ArmorTaken(D.Defense(), Level)));
        }
        float party = Progression.PartyMul(), th = Overworld || Ambusher ? Threat.Level : 0;
        float hpMul = party * TierHp * (1 + th * Threat.HpP / 100f), dmgMul = party * TierDmg * (1 + th * Threat.DmgP / 100f);
        if (Summoned) { hpMul *= .6f; dmgMul *= .8f; }
        float ratio = keepRatio && MaxHp > 0 ? Mathf.Clamp(Hp / MaxHp, 0, 1) : 1;
        MaxHp = Mathf.Max(1, hp * hpMul); Damage = dmg * dmgMul; Hp = MaxHp * ratio;
        if (_label != null && IsInstanceValid(_label) && !Summoned) { _label.Text = (UpgradeLine() + ShownName).TrimEnd('\n'); RefreshBadge(); }
    }
    public float Hp, MaxHp, Damage;
    public bool Dead => _state == State.Dead;
    public bool Active { get; private set; } = true;
    public float RespawnTime;
    /// <summary>Camp streaming (Zones.StreamTick): made already dead this many seconds (a parked camp member still waiting to respawn); -1 = alive.</summary>
    public float StartDead = -1;
    /// <summary>Seconds since it died (camp parking keeps the respawn clock).</summary>
    public float DeadFor => Dead ? _deadT : 0;
    public Enemy? Owner_;
    // ---- multiplayer: NetIdx = index in World.NetEnemies (overworld enemies, same order on every machine).
    // A puppet mirrors the host's copy and forwards hits to it; a proxy is the invisible stand-in for a duel opponent.
    public int NetIdx = -1; public bool Puppet, Proxy; public long DuelPeer;
    long _lastPeer = -1; Vector3 _netPos; float _netYaw; bool _netHas; float _heroT; Node3D? _hero;

    State _state = State.Idle;
    float _timer, _stun, _flash, _gravity, _yaw, _deadT, _summonT, _breathT, _breathCd = 6f, _tick;
    Vector3 _kb, _home, _recoilDir = Vector3.Back; float _recoilT, _recoilK;
    readonly List<Node3D> _legs = new(); float _legPh, _grazeT; Vector3 _grazeTo;
    Node3D _body = null!; StepEase _stepE;   // _stepE: the drawn body easing over a block step (BlockStep)
    /// <summary>
    /// A tintable surface of the drawn body: the mesh, its surface (-1 = MaterialOverride) and its shared base material (MatCache).
    /// The hit flash, wind-up red and status tint swap in the shared material of the wanted colour (never edit one: every monster of
    /// the look draws it); the death fade is the mesh's own Transparency. Glow: the flash also lights it white (procedural animals).
    /// </summary>
    struct TintSlot { public GeometryInstance3D G; public int S; public BaseMaterial3D Src; public bool Glow; }
    readonly List<TintSlot> _mats = new();
    /// <summary>Build time: the materials made by Mat(), whose baked meshes become tint slots (BakeParts).</summary>
    readonly HashSet<Material> _tintMats = new();
    /// <summary>The dragon's breath put its glow out (it stays out, as before).</summary>
    bool _noEmit;
    Label3D _label = null!;
    float _scale = 1f, _launch;
    bool _meleeSwing; int _summoned;

    public float ScaleF() => _scale;
    /// <summary>Where it was placed (and respawns): the same on every machine, so friends' copies can be matched to the host's (World.Reconcile).</summary>
    public Vector3 Home => _home == Vector3.Zero && !IsInsideTree() ? Position : _home;
    /// <summary>Seconds since the host last told us about this puppet.</summary>
    float _netAge = 99f;
    /// <summary>An overworld copy of a host monster that the host has not updated lately: it may have died, moved or respawned out of our sight, so it is not drawn.</summary>
    bool StalePuppet => Puppet && DuelPeer == 0 && !FromDungeon && NetIdx >= 0 && _netAge > 1.5f;
    /// <summary>Upgrades rolled in a dungeon (gear tiers have depth > 0 and are not counted).</summary>
    public int UpgradeCount() { int n = 0; if (Mods != null) foreach (var m in Mods) if (m.Id != "") n++; return n; }
    /// <summary>"Frenzied, Venomous" plus the gear tier, shown above the name.</summary>
    public string UpgradeLine()
    {
        if (Mods == null || Mods.Count == 0) return "";
        var up = new List<string>(); string gear = "";
        foreach (var m in Mods) if (m.Id != "") up.Add(m.Name); else gear = m.Name;
        return (up.Count > 0 ? string.Join(", ", up) : "") + (gear != "" ? (up.Count > 0 ? "  [" + gear + "]" : "[" + gear + "]") : "") + "\n";
    }
    public float HeightM() => Def.Model != "" ? (Def.H > 0 ? Def.H : 1.6f) * _scale + Def.Lift : Def.Kind == "quad" ? Def.R * (2.4f + 0.75f * (LegK() - 1f)) : Def.Kind == "dragon" ? 5f : 1.9f * _scale;
    /// <summary>A-04: this monster's melee can reach the target's height (the hero's standing height: a jump does not dodge it, a ledge does).</summary>
    bool CanReachUp(Node3D? target) => target != null && Melee.Reaches(GlobalPosition.Y, HeightM(), target is Player hero ? hero.StandY : target.GlobalPosition.Y, Player.HeroHeight);
    float LegK() => Def.Look == "deer" ? 1.8f : Def.Look == "rabbit" ? 0.55f : Def.Look == "boar" ? 0.75f : 1f; // leg length relative to a wolf

    /// <summary>A shared body colour (MatCache); the parts drawn with it become tint slots when baked.</summary>
    StandardMaterial3D Mat(Color c, float emission = 0f)
    {
        var m = MatCache.Colored(c, 0.85f, emission);
        _tintMats.Add(m); return m;
    }
    void SlotAdd(GeometryInstance3D g, int s, BaseMaterial3D src, bool glow = false) => _mats.Add(new TintSlot { G = g, S = s, Src = src, Glow = glow });
    static void SlotSet(in TintSlot t, Material m)
    {
        if (!IsInstanceValid(t.G)) return;
        if (t.S < 0) { if (t.G.MaterialOverride != m) t.G.MaterialOverride = m; }
        else if (t.G is MeshInstance3D mi && mi.GetSurfaceOverrideMaterial(t.S) != m) mi.SetSurfaceOverrideMaterial(t.S, m);
    }
    BaseMaterial3D SlotBase(in TintSlot t) => _noEmit && t.Src.EmissionEnabled ? MatCache.Variant(t.Src, "noemit", d => d.EmissionEnabled = false) : t.Src;
    /// <summary>Every tint slot to its colour: flash = white (glow slots lit white too); else the base, reddened by the wind-up w, then the status tint.</summary>
    void Paint(bool flash, float w, Color st)
    {
        foreach (var t in _mats)
        {
            var b = SlotBase(t);
            Material m;
            if (flash) m = t.Glow ? MatCache.Variant(b, "flashglow", d => { d.AlbedoColor = Colors.White; d.EmissionEnabled = true; d.Emission = Colors.White; d.EmissionEnergyMultiplier = .9f; }) : MatCache.Albedo(b, Colors.White);
            else
            {
                var c = b.AlbedoColor; if (w > 0) c = c.Lerp(new Color(1, 0.2f, 0.1f), w);
                if (st.A > 0) c = c.Lerp(new Color(st.R, st.G, st.B), st.A);
                m = MatCache.Albedo(b, c);
            }
            SlotSet(t, m);
        }
    }
    /// <summary>
    /// Hero forms (PlayerForm, RemoteHeroForm): every surface override of this body swapped for a shared variant tinted by tint and / or
    /// glowing in glow (it used to change the body's own copies, which are shared now); its tint slots keep the variant as their base.
    /// </summary>
    public void FormRecolour(Color? tint, Color? glow)
    {
        if (_body == null || !IsInstanceValid(_body) || tint == null && glow == null) return;
        string tag = "form|" + (tint is { } tt ? MatCache.Hex(tt) : "-") + "|" + (glow is { } gg ? MatCache.Hex(gg) : "-");
        var map = new Dictionary<BaseMaterial3D, BaseMaterial3D>();
        BaseMaterial3D V(BaseMaterial3D m)
        {
            if (map.TryGetValue(m, out var v)) return v;
            return map[m] = MatCache.Variant(m, tag, x =>
            {
                if (tint is { } t) x.AlbedoColor *= t;
                if (glow is { } g) { x.EmissionEnabled = true; x.Emission = g; x.EmissionEnergyMultiplier = .9f; }
            });
        }
        for (int i = 0; i < _mats.Count; i++) if (_mats[i].S >= 0) { var t = _mats[i]; t.Src = V(t.Src); _mats[i] = t; }
        foreach (var n in _body.FindChildren("*", "MeshInstance3D", true, false))
            if (n is MeshInstance3D mi && mi.Mesh != null)
                for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                    if (mi.GetSurfaceOverrideMaterial(s) is BaseMaterial3D m) mi.SetSurfaceOverrideMaterial(s, V(m));
        _tk = (-1, 0, default);
    }
    /// <summary>Back to the base materials, fully opaque (respawn, pooling).</summary>
    void PaintReset() { foreach (var t in _mats) { SlotSet(t, SlotBase(t)); if (IsInstanceValid(t.G)) t.G.Transparency = 0; } }
    /// <summary>The death fade: 0 = opaque .. 1 = gone, per mesh (no material change).</summary>
    void Fade(float k) { foreach (var t in _mats) if (IsInstanceValid(t.G)) t.G.Transparency = k; }

    public override void _Ready()
    {
        using var _prof = Prof.Scope(Prof.EnemySpawn);   // frame profiler: a monster made (Prof.cs)
        Def = DefOverride ?? EnemyDb.Get(Type);
        if (DefOverride == null && Mods != null && Mods.Count > 0) Def = Progression.Apply(Def, Mods, out _xpMul, out _lootBonus);
        if (DefOverride != null) { MaxHp = Hp = Def.Hp; Damage = Def.Dmg; }
        else if (!PetBody) Rescale(false);
        if (Def.Reach <= 0) Def.Reach = 2.2f;
        _home = GlobalPosition;
        // moves on physics ticks, drawn interpolated every frame (the scene root has interpolation off: CameraRig)
        PhysicsInterpolationMode = PhysicsInterpolationModeEnum.On; ResetPhysicsInterpolation();
        _gravity =(float)ProjectSettings.GetSetting("physics/3d/default_gravity");
        if (!PetBody) { AddToGroup("enemies"); _reg = true; _EnterTree(); AnimLodHook(); }   // a pet's body (Pet.cs, the pets menu preview, a ridden pet) is only the model
        CollisionLayer = PetBody ? 0u : 2u; CollisionMask = PetBody ? 0u : 1u | 2u;
        _scale = Def.Scale <= 0 ? 1f : Def.Scale;
        float r = Def.R, s = _scale;
        bool quad = Def.Kind == "quad", dragon = Def.Kind == "dragon";
        float h = Def.Model != "" ? Mathf.Max(.6f, (Def.H > 0 ? Def.H : 1.6f) * s) : quad ? HeightM() : dragon ? 5f : 1.8f * s;
        if (!PetBody) AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = Mathf.Min(r, h / 2 - 0.01f), Height = h }, Position = new Vector3(0, h / 2, 0) });
        if (!WaitBody()) BuildShape();   // past the frame's model builds: an empty body now, the real one on a later frame (EnemyPool.cs)
        float labelY = _mdl != null || _bodyWait && (Def.Model != "" || Def.Proc != "") ? HeightM() + .1f : quad ? r * 2.6f : dragon ? 6.2f : 2.2f * s;
        _label = new Label3D
        {
            Text = Summoned ? "" : (UpgradeLine() + ShownName).TrimEnd('\n'), FontSize = 26, OutlineSize = 6, PixelSize = 0.006f, OutlineModulate = new Color(.04f, .03f, .03f, .95f),
            // parchment names; elites/bosses gold; pack leaders amber; upgraded dungeon monsters blue (one upgrade) or gold (two or more)
            Modulate = Def.Boss ? new Color(1f, .8f, .3f) : Leader ? new Color(1f, .68f, .38f) : UpgradeCount() >= 2 ? new Color(1f, .82f, .3f) : UpgradeCount() == 1 ? new Color(.55f, .75f, 1f) : new Color(.93f, .88f, .75f),
            // depth-tested (no names through walls or hills) and only within a fair distance, fading out
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Position = new Vector3(0, labelY + 0.3f, 0), NoDepthTest = false,
            VisibilityRangeEnd = Def.Boss || dragon ? 90f : 26f, VisibilityRangeEndMargin = 5f, VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self,
        };
        AddChild(_label); if (Proxy) _label.Visible = false;
        BuildPlate(labelY + 0.3f);
        // upgraded dungeon monsters glow in their rarity colour, so they read in dark halls and you can pick your fights
        if (FromDungeon && UpgradeCount() > 0 && !Def.Boss)
        {
            _aura = new OmniLight3D { LightColor = _label.Modulate, OmniRange = 3.4f, LightEnergy = 1.1f + .25f * UpgradeCount(), ShadowEnabled = false, Position = new Vector3(0, Mathf.Min(1.2f, HeightM() * .5f), 0), DistanceFadeEnabled = true, DistanceFadeBegin = 40, DistanceFadeLength = 10 };
            AddChild(_aura);
        }
        _yaw = (float)GD.RandRange(0, Mathf.Tau);
        if (Def.Kind == "dragon") _state = State.Sleep;
        // arena waves, summoned adds and ambushers come for you at once; everything else (dungeon monsters too) wanders until it notices you
        if (Arena || Summoned) { _state = State.Chase; AnyRealm = true; }
        if (FromDungeon) AnyRealm = true;
        if (Ambusher) _state = State.Chase;
        _summonT = (float)GD.RandRange(5, 9);
        if (PetBody) { _state = State.Idle; _label.Visible = false; _yaw = 0; if (_aura != null) _aura.Visible = false; return; }
        if (StartDead >= 0)
        {
            _state = State.Dead; _deadT = StartDead; Hp = 0; CollisionLayer = 0; CollisionMask = 1; Visible = false; _label.Visible = false;
            _fallAxis = Vector3.Right; _dustDone = true; _body.Visible = false;
        }
        if (_bodyWait) WaitHold();
    }

    /// <summary>The drawn body (model, procedural animal, character model or built shapes) under a new "Body" node.</summary>
    void BuildShape()
    {
        using var _prof = Prof.Scope(Prof.EnemyBuild);
        _poolKey = PoolKey(); if (_poolKey != "" && TakeBody()) return;   // a body of this look kept from a dead monster (EnemyPool.cs)
        float r = Def.R, s = _scale;
        bool quad = Def.Kind == "quad", dragon = Def.Kind == "dragon", wraith = Def.Kind == "wraith";
        Color col = Def.Color != 0x888888 ? JsonUtil.Hex(Def.Color) : DefaultColor(Type);
        if (Realm_() == 1 && Def.Color == 0x888888) col = col.Lerp(new Color(0.5f, 0.35f, 0.75f), 0.4f);
        _body = new Node3D { Name = "Body" }; AddChild(_body);
        var main = Mat(col, quad && Def.Emissive ? 0.6f : 0f); var dark = Mat(col.Darkened(0.5f)); var glow = Mat(wraith || Def.Emissive ? new Color(0.7f, 0.4f, 1f) : new Color(1f, 0.3f, 0.2f), 2f);   // (an emissive four-legged body glows in its own colour: BuildQuad)
        if (Proxy) { }   // a duel stand-in has no body of its own: the remote hero is drawn instead
        else if (IsDummy && BuildDummyBody()) { }   // a training dummy (TrainingDummy.cs)
        else if (Duelist && Avatar.Available) BuildDuelist();   // the Shadow Duel boss wears the hero (EnemyDuelist.cs)
        else if (Scarletta && Avatar.Available) BuildScarletta();   // the raid boss of the Rotting Hollow (EnemyScarletta.cs)
        else if (IsRaid && Avatar.Available) BuildRaid();             // the raid bosses of data/raids.json (EnemyRaid.cs)
        else if (IsShade && Avatar.Available) BuildShade();          // a black mirror of a party member (EnemyShade.cs)
        else if (Def.Proc != "" && BuildCreature()) { }     // a procedural animal body (data/creatures.json, EnemyCreature.cs)
        else if (Def.Model != "" && BuildModel(col)) { }   // an animated monster model (data/enemies.json "model")
        else if (quad) BuildQuad(r, main, dark, glow, col);
        else if (dragon)
        {
            Add(new CapsuleMesh { Radius = 1.6f, Height = 5.5f }, main, new Vector3(0, 2.2f, 0.4f), new Vector3(Mathf.Pi / 2, 0, 0));
            Add(new CapsuleMesh { Radius = 0.7f, Height = 3.2f }, main, new Vector3(0, 3.6f, -2.7f), new Vector3(-0.9f, 0, 0));
            Add(new BoxMesh { Size = new Vector3(1.1f, 0.9f, 1.8f) }, main, new Vector3(0, 4.7f, -3.9f));
            Add(new BoxMesh { Size = new Vector3(0.25f, 0.25f, 0.2f) }, glow, new Vector3(0.4f, 4.9f, -4.8f)); Add(new BoxMesh { Size = new Vector3(0.25f, 0.25f, 0.2f) }, glow, new Vector3(-0.4f, 4.9f, -4.8f));
            Add(new BoxMesh { Size = new Vector3(6f, 0.12f, 3f) }, dark, new Vector3(4f, 3.4f, 0.6f), new Vector3(0, 0, 0.5f)); Add(new BoxMesh { Size = new Vector3(6f, 0.12f, 3f) }, dark, new Vector3(-4f, 3.4f, 0.6f), new Vector3(0, 0, -0.5f));
            Add(new CylinderMesh { TopRadius = 0.05f, BottomRadius = 0.7f, Height = 5f }, main, new Vector3(0, 1.4f, 4.6f), new Vector3(Mathf.Pi / 2.3f, 0, 0));
        }
        else if (wraith)
        {
            var ghost = MatCache.Get("enemy.ghost", () => new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.35f, 0.85f, 0.65f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, EmissionEnabled = true, Emission = new Color(0.4f, 0.2f, 0.8f), EmissionEnergyMultiplier = 0.8f });
            Add(new CylinderMesh { TopRadius = r * 0.7f, BottomRadius = 0.05f, Height = 2.1f }, ghost, new Vector3(0, 1.2f, 0));
            Add(new SphereMesh { Radius = r * 0.6f, Height = r * 1.2f }, ghost, new Vector3(0, 2.3f, 0));
            Add(new BoxMesh { Size = new Vector3(0.12f, 0.1f, 0.1f) }, glow, new Vector3(0.15f, 2.35f, -r * 0.5f)); Add(new BoxMesh { Size = new Vector3(0.12f, 0.1f, 0.1f) }, glow, new Vector3(-0.15f, 2.35f, -r * 0.5f));
        }
        else if (Avatar.Available && Avatar.Foe(Type) is { } fc) BuildAvatar(fc, s);
        else BuildHumanoid(r, s, col, main, dark, glow);
        BakeParts(); if (_mdl == null) CharRim.Apply(_body); AddLook(_mdl != null ? _mdl.FindChild("Skeleton3D", true, false) as Skeleton3D : _av?.Skel);
        AddGrip();   // an armed monster model holds its weapon up and swings it (EnemyKit.cs EnemyGrip)
    }

    /// <summary>
    /// World Lab (scripts/dev/WorldLab.cs): draws this monster again from the current data (enemies.json model, h, size, tint; look.json
    /// kaykitMonsters; creatures.json; avatar.json enemies). The collision capsule, name plate, stats and AI state stay as they are.
    /// The bosses with their own brains (duelist, Scarletta, shades), stand-ins and pet bodies are left alone. False = not remade.
    /// </summary>
    public bool RemakeBody()
    {
        if (Proxy || Duelist || Scarletta || IsRaid || IsShade || PetBody || !IsInsideTree() || _body == null || !IsInstanceValid(_body)) return false;
        EnsureBody(); PoolClear();   // (World Lab edits the data: the kept bodies may be of the old look)
        if (DefOverride == null && (Mods == null || Mods.Count == 0))
        {
            var fresh = EnemyDb.Get(Type); float reach = Def.Reach;
            if (!ReferenceEquals(fresh, Def)) { Def = fresh; if (Def.Reach <= 0) Def.Reach = reach; }
            _scale = Def.Scale <= 0 ? 1f : Def.Scale;
        }
        bool vis = _body.Visible; var old = _body; RemoveChild(old); old.QueueFree();
        _mats.Clear(); _tintMats.Clear(); _legs.Clear(); _parts.Clear();
        _mdl = null; _mdlAp = null; _av = null; _cm = null; _aCur = "";
        BuildShape(); _body.Visible = vis; _bodyRun = true; _tk = (-1, 0, default);   // (a fresh body processes; its materials take the tint again)
        return true;
    }
    /// <summary>World Lab calm: a hunting monster stops and walks home.</summary>
    public void Pacify() { if (!Dead && (_state == State.Chase || _state == State.Wind || _state == State.Recover || _state == State.Breath || _state == State.Strike)) _state = State.Return; }

    // ---- nameplate: name + small level badge + thin hp bar; shown only for the target, hunters, bosses and anything close
    Label3D? _badge; MeshInstance3D? _barBack, _barFill; QuadMesh? _fillMesh; StandardMaterial3D? _backMat, _fillMat;
    float _plateA, _plateChk, _plateWant, _barRatio = 1f, _badgeLvl = -999; Color _nameCol, _nameOut;
    const float BarW = 1.1f, BarH = 0.07f;

    void BuildPlate(float y)
    {
        _nameCol = _label.Modulate; _nameOut = _label.OutlineModulate;
        _label.Modulate = _nameCol with { A = 0 }; _label.OutlineModulate = _nameOut with { A = 0 }; _label.Visible = false;
        _label.Position = new Vector3(0, y + 0.04f, 0);
        if (Summoned || Proxy) return;
        _badge = new Label3D { FontSize = 20, OutlineSize = 5, PixelSize = 0.006f, OutlineModulate = _nameOut with { A = 0 }, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            Position = new Vector3(0, y + 0.04f, 0), NoDepthTest = false, HorizontalAlignment = HorizontalAlignment.Left, Visible = false };
        AddChild(_badge); RefreshBadge();
        // one shared pair of bar materials for every monster: the plate's fade is each mesh's own Transparency
        _backMat = MatCache.Get("enemy.plateBack", () => new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(.05f, .03f, .03f, .8f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = false });
        _fillMat = MatCache.Get("enemy.plateFill", () => new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(.72f, .12f, .1f, 1f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = false });
        _fillMesh = new QuadMesh { Size = new Vector2(BarW, BarH * .7f) };
        _barBack = new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(BarW + .04f, BarH + .04f) }, MaterialOverride = _backMat, Position = new Vector3(0, y - 0.04f, 0), Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Transparency = 1f };
        _barFill = new MeshInstance3D { Mesh = _fillMesh, MaterialOverride = _fillMat, Position = new Vector3(0, y - 0.04f, 0.002f), Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Transparency = 1f };
        AddChild(_barBack); AddChild(_barFill);
    }

    void RefreshBadge()
    {
        if (_badge == null || DefOverride != null) { if (_badge != null) _badge.Text = ""; return; }
        int hl = Game.D.Level, d = Level - hl;
        _badge.Text = Level.ToString();
        var c = d >= 6 ? new Color(.9f, .3f, .25f) : d >= 3 ? new Color(.95f, .68f, .25f) : d <= -6 ? new Color(.55f, .55f, .55f) : new Color(.88f, .83f, .7f);
        _badge.Modulate = c with { A = _plateA }; _badgeLvl = hl;
        _badge.Position = new Vector3(0, _label.Position.Y, 0);
        // sit to the right of the name (billboard-local offset via the label's own width is not available, so estimate from the text length)
        int ml = 0; foreach (var ln in _label.Text.Split('\n')) ml = Mathf.Max(ml, ln.Length);
        _badge.Offset = new Vector2(ml * 6.6f + 12f, 0);
    }

    /// <summary>Settings > Interface "Nameplates": name, badge and bar sizes; the name moves up as it grows so it clears the bar.</summary>
    float _plateK = 1f, _plateY = float.NaN;
    void PlateSize()
    {
        float k = UiScale.Hud("plates"); if (Mathf.Abs(k - _plateK) < .001f) return;
        if (float.IsNaN(_plateY)) _plateY = _label.Position.Y;
        _plateK = k; _label.PixelSize = .006f * k; _label.Position = _label.Position with { Y = _plateY + (k - 1f) * .08f };
        if (_badge != null) { _badge.PixelSize = .006f * k; RefreshBadge(); }
        if (_barBack?.Mesh is QuadMesh bq) bq.Size = new Vector2(BarW + .04f, BarH + .04f) * k;
        _barRatio = 2f;   // the fill is rebuilt at the new size on the next check
    }

    // ---- plate budget: the PlateMax nearest monsters that want a plate (hunting or within 12 m), worked out at most 5 times a second
    const int PlateMax = 4;
    static readonly List<(float d, Enemy e)> _gateList = new(); static readonly HashSet<Enemy> _gateOk = new(); static ulong _gateMs;
    static bool PlateGate(Enemy me)
    {
        ulong now = Time.GetTicksMsec();
        if (now - _gateMs > 200)
        {
            _gateMs = now; _gateList.Clear(); _gateOk.Clear();
            if (Player.Instance is { } pl)
            {
                var pp = pl.GlobalPosition;
                foreach (var e in All)
                {
                    if (!IsInstanceValid(e) || e.Dead || e.Proxy || e.Def.Boss || !e.IsInsideTree()) continue;
                    float d = e.GlobalPosition.DistanceTo(pp);
                    if (e.Hunting || d < 12f) _gateList.Add((d, e));
                }
                _gateList.Sort((a, b) => a.d.CompareTo(b.d));
                for (int i = 0; i < _gateList.Count && i < PlateMax; i++) _gateOk.Add(_gateList[i].e);
            }
        }
        return _gateOk.Contains(me);
    }

    void PlateTick(float dt, float distP)
    {
        _plateChk -= dt;
        if (_plateChk <= 0)
        {
            _plateChk = .2f + (float)GD.Randf() * .05f;
            bool want = !Dead && !Proxy && (Targeting.Current == this || Hunting || (Def.Boss && distP < 90f) || distP < 12f);
            // not right at the lens: a monster between the camera and the hero drew its name huge across the screen (autoplay, 2026-12-06)
            if (want && GetViewport()?.GetCamera3D() is { } cam && cam.GlobalPosition.DistanceTo(GlobalPosition + Vector3.Up * .8f) < 3f + Def.R * ScaleF()) want = false;
            // a pack showed every name at once, stacked into an unreadable heap (autoplay 2026-12-06, dungeon shot 0138): only the nearest
            // few plain monsters keep their plates; the target and bosses always do
            if (want && Targeting.Current != this && !Def.Boss && !PlateGate(this)) want = false;
            _plateWant = want ? 1f : 0f;
            if (_badge != null && Game.D.Level != _badgeLvl) RefreshBadge();
            PlateSize();
            if (_plateWant > 0 && _fillMesh != null && MaxHp > 0)
            {
                float r = Mathf.Clamp(Hp / MaxHp, 0, 1);
                if (Mathf.Abs(r - _barRatio) > .002f)
                {
                    _barRatio = r; float w = Mathf.Max(.001f, r * BarW);
                    _fillMesh.Size = new Vector2(w, BarH * .7f) * _plateK; _fillMesh.CenterOffset = new Vector3(-(BarW - w) * .5f * _plateK, 0, 0);
                }
            }
        }
        if (Mathf.Abs(_plateA - _plateWant) < .001f && (_plateA > 0 || !_label.Visible)) return;
        _plateA = Mathf.MoveToward(_plateA, _plateWant, dt / .25f);
        bool vis = _plateA > .003f && !Dead;
        if (_label.Visible != vis && !Summoned) _label.Visible = vis;
        _label.Modulate = _nameCol with { A = _plateA }; _label.OutlineModulate = _nameOut with { A = _nameOut.A * _plateA };
        if (_badge != null)
        {
            _badge.Visible = vis; _badge.Modulate = _badge.Modulate with { A = _plateA }; _badge.OutlineModulate = _nameOut with { A = _nameOut.A * _plateA };
            bool bar = vis && _barRatio < .999f && Hp > 0;
            _barBack!.Visible = bar; _barFill!.Visible = bar;
            _barBack.Transparency = 1f - _plateA; _barFill.Transparency = 1f - _plateA;   // (shared materials: the fade is per mesh)
        }
    }

    // body parts are collected and merged per (parent, material) after building: one draw call per material instead of one per box.
    // Flash and wind-up tint still work because they change the shared materials.
    readonly List<(Node3D parent, Mesh m, Material mat, Transform3D t)> _parts = new();
    void Add(Mesh m, Material mat, Vector3 pos, Vector3? rot = null, Node3D? parent = null, Vector3? scl = null)
        => _parts.Add((parent ?? _body, m, mat, new Transform3D(Basis.FromEuler(rot ?? Vector3.Zero).Scaled(scl ?? Vector3.One), pos)));

    /// <summary>
    /// Two-legged foe: tapered torso and hips, walking legs on hip pivots, arms, head with glowing eyes, and gear by type
    /// (goblin ears and nose, skeleton ribs and skull sockets, bandit hood and mask, archer bow and quiver, brute belly, horns and club, boss crown and cape).
    /// </summary>
    void BuildHumanoid(float r, float s, Color col, StandardMaterial3D main, StandardMaterial3D dark, StandardMaterial3D glow)
    {
        bool skel = Type == "skeleton", gob = Type == "goblin", brute = Type == "brute" || Type == "warchief" || Type == "golem", archer = Type == "archer", bandit = Type == "bandit";
        float w = brute ? 1.35f : gob ? .9f : 1f;                                           // girth
        var skinC = skel ? new Color(.86f, .83f, .72f) : gob || Type == "warchief" ? new Color(.42f, .62f, .28f) : brute ? new Color(.62f, .48f, .36f) : new Color(.84f, .66f, .52f);
        var skin = Mat(skinC); var steel = Mat(Def.Boss ? new Color(.72f, .76f, .86f) : new Color(.6f, .62f, .66f)); var leather = Mat(new Color(.3f, .2f, .12f));
        var cloth = skel ? Mat(new Color(.25f, .22f, .2f)) : main;
        float hipY = .9f * s;
        // legs
        foreach (float sx in new[] { -1f, 1f })
        {
            var hip = new Node3D { Position = new Vector3(sx * .15f * s * w, hipY, 0) }; _body.AddChild(hip); _legs.Add(hip);
            Add(new CylinderMesh { TopRadius = (skel ? .06f : .12f) * s * w, BottomRadius = (skel ? .05f : .09f) * s * w, Height = .5f * s, RadialSegments = 8 }, skel ? skin : dark, new Vector3(0, -.25f * s, 0), null, hip);
            Add(new CylinderMesh { TopRadius = (skel ? .05f : .09f) * s * w, BottomRadius = (skel ? .045f : .08f) * s * w, Height = .38f * s, RadialSegments = 8 }, skel ? skin : leather, new Vector3(0, -.66f * s, 0), null, hip);
            Add(new BoxMesh { Size = new Vector3(.15f, .1f, .26f) * s * w }, leather, new Vector3(0, -.85f * s, -.05f * s), null, hip);
        }
        // torso
        if (skel)
        {
            Add(new CylinderMesh { TopRadius = .05f * s, BottomRadius = .05f * s, Height = .6f * s, RadialSegments = 6 }, skin, new Vector3(0, 1.2f * s, .05f * s));
            for (int i = 0; i < 4; i++) Add(new TorusMesh { InnerRadius = .17f * s - i * .012f * s, OuterRadius = .2f * s - i * .012f * s, Rings = 12, RingSegments = 4 }, skin, new Vector3(0, (1.42f - i * .1f) * s, 0), null, null, new Vector3(1, 1, .8f));
            Add(new CylinderMesh { TopRadius = .2f * s, BottomRadius = .16f * s, Height = .14f * s, RadialSegments = 8 }, skin, new Vector3(0, .98f * s, 0));
        }
        else
        {
            Add(new CylinderMesh { TopRadius = .3f * s * w, BottomRadius = .23f * s * w, Height = .55f * s, RadialSegments = 12 }, cloth, new Vector3(0, 1.3f * s, 0));
            Add(new SphereMesh { Radius = .29f * s * w, Height = .24f * s, RadialSegments = 12, Rings = 4 }, cloth, new Vector3(0, 1.56f * s, 0));
            Add(new CylinderMesh { TopRadius = .23f * s * w, BottomRadius = .26f * s * w, Height = .28f * s, RadialSegments = 12 }, dark, new Vector3(0, .98f * s, 0));
            Add(new CylinderMesh { TopRadius = .245f * s * w, BottomRadius = .255f * s * w, Height = .07f * s, RadialSegments = 12 }, leather, new Vector3(0, 1.08f * s, 0));
            if (brute) Add(new SphereMesh { Radius = .3f * s, Height = .55f * s, RadialSegments = 12, Rings = 6 }, Mat(skinC.Darkened(.05f)), new Vector3(0, 1.2f * s, -.14f * s));
            foreach (float sx in new[] { -1f, 1f }) if (!gob) Add(new SphereMesh { Radius = .15f * s * w, Height = .18f * s, RadialSegments = 8, Rings = 3, IsHemisphere = true }, Def.Boss || bandit ? steel : leather, new Vector3(sx * .33f * s * w, 1.5f * s, 0), new Vector3(0, 0, -sx * .4f));
        }
        // arms (right arm forward holding the weapon, left arm hanging)
        foreach (float sx in new[] { -1f, 1f })
        {
            var sh = new Vector3(sx * .36f * s * w, 1.48f * s, 0); var hand = sx > 0 ? new Vector3(.45f * s * w, 1.1f * s, -.25f * s) : new Vector3(-.42f * s * w, .98f * s, .05f * s);
            var d = hand - sh; var mid = (sh + hand) / 2; var basis = Basis.LookingAt(d.Normalized(), Mathf.Abs(d.Normalized().Y) > .95f ? Vector3.Right : Vector3.Up);
            _parts.Add((_body, new CapsuleMesh { Radius = (skel ? .045f : .08f) * s * w, Height = d.Length() + .1f * s, RadialSegments = 8, Rings = 2 }, skel ? skin : cloth, new Transform3D(basis * Basis.FromEuler(new Vector3(Mathf.Pi / 2, 0, 0)), mid)));
            Add(new SphereMesh { Radius = .075f * s * w, Height = .15f * s * w, RadialSegments = 8, Rings = 4 }, skel ? skin : leather, hand);
        }
        // head
        var hp = new Vector3(0, 1.8f * s, 0); float hr = (gob ? .2f : .18f) * s * (brute ? 1.1f : 1f);
        Add(new CylinderMesh { TopRadius = .07f * s, BottomRadius = .09f * s, Height = .14f * s, RadialSegments = 8 }, skin, new Vector3(0, 1.64f * s, 0));
        Add(new SphereMesh { Radius = hr, Height = hr * (skel ? 2.1f : 2f), RadialSegments = 12, Rings = 6 }, skin, hp);
        foreach (float sx in new[] { -1f, 1f })
        {
            if (skel) Add(new SphereMesh { Radius = hr * .28f, Height = hr * .5f, RadialSegments = 8, Rings = 4 }, Mat(new Color(.05f, .04f, .04f)), hp + new Vector3(sx * hr * .38f, hr * .1f, -hr * .8f));
            Add(new SphereMesh { Radius = hr * .13f, Height = hr * .26f, RadialSegments = 6, Rings = 3 }, glow, hp + new Vector3(sx * hr * .38f, hr * .1f, -hr * .88f));
            if (gob) Add(new CylinderMesh { TopRadius = 0, BottomRadius = hr * .3f, Height = hr * 1.5f, RadialSegments = 6 }, skin, hp + new Vector3(sx * hr * 1.2f, hr * .25f, 0), new Vector3(0, 0, -sx * 1.25f));
            if (brute || Type == "warchief") Add(new CylinderMesh { TopRadius = 0, BottomRadius = hr * .22f, Height = hr * 1.1f, RadialSegments = 6 }, Mat(new Color(.9f, .86f, .75f)), hp + new Vector3(sx * hr * .7f, hr * .75f, -hr * .1f), new Vector3(-.3f, 0, -sx * .6f));
        }
        if (gob) Add(new CylinderMesh { TopRadius = hr * .05f, BottomRadius = hr * .2f, Height = hr * .7f, RadialSegments = 6 }, skin, hp + new Vector3(0, -hr * .15f, -hr * 1.05f), new Vector3(-Mathf.Pi / 2.2f, 0, 0));
        if (bandit || archer)
        {
            var hood = Mat(archer ? new Color(.22f, .32f, .18f) : new Color(.25f, .2f, .17f));
            Add(new SphereMesh { Radius = hr * 1.18f, Height = hr * 1.5f, RadialSegments = 12, Rings = 5, IsHemisphere = true }, hood, hp + new Vector3(0, hr * .05f, hr * .1f), new Vector3(-.35f, 0, 0));
            Add(new CylinderMesh { TopRadius = 0, BottomRadius = hr * .55f, Height = hr * 1.2f, RadialSegments = 8 }, hood, hp + new Vector3(0, hr * .25f, hr * .9f), new Vector3(1.2f, 0, 0));
            if (bandit) Add(new BoxMesh { Size = new Vector3(hr * 1.7f, hr * .55f, hr * .3f) }, Mat(new Color(.12f, .1f, .1f)), hp + new Vector3(0, -hr * .35f, -hr * .78f));
        }
        if (Def.Boss) for (int k = 0; k < 6; k++) { float a = k / 6f * Mathf.Tau; Add(new CylinderMesh { TopRadius = 0, BottomRadius = hr * .16f, Height = hr * .7f, RadialSegments = 5 }, Mat(new Color(.9f, .72f, .3f), .4f), hp + new Vector3(Mathf.Cos(a) * hr * .75f, hr * .9f, Mathf.Sin(a) * hr * .75f)); }
        if (Def.Boss || Type == "revenant") Add(new BoxMesh { Size = new Vector3(.62f * s * w, 1.1f * s, .04f) }, Mat(col.Darkened(.6f)), new Vector3(0, 1.0f * s, .3f * s), new Vector3(-.12f, 0, 0));
        // weapon in the right hand
        var rh = new Vector3(.45f * s * w, 1.1f * s, -.25f * s);
        if (archer)
        {
            var wood = Mat(new Color(.45f, .3f, .16f));
            Add(new TorusMesh { InnerRadius = .5f * s, OuterRadius = .54f * s, Rings = 16, RingSegments = 4 }, wood, rh + new Vector3(0, 0, .25f * s), new Vector3(0, 0, Mathf.Pi / 2), null, new Vector3(1, 1, .45f));
            Add(new CylinderMesh { TopRadius = .09f * s, BottomRadius = .08f * s, Height = .55f * s, RadialSegments = 8 }, leather, new Vector3(.12f * s, 1.35f * s, .27f * s), new Vector3(.35f, 0, -.3f));
        }
        else if (brute || Def.Slam)
        {
            float cl = 1.3f * s; var wood = Mat(new Color(.4f, .27f, .15f));
            Add(new CylinderMesh { TopRadius = .14f * s, BottomRadius = .05f * s, Height = cl, RadialSegments = 8 }, wood, rh + new Vector3(0, 0, -cl / 2), new Vector3(-Mathf.Pi / 2, 0, 0));
            for (int k = 0; k < 4; k++) Add(new CylinderMesh { TopRadius = 0, BottomRadius = .04f * s, Height = .12f * s, RadialSegments = 4 }, steel, rh + new Vector3(Mathf.Cos(k * 1.57f) * .13f * s, Mathf.Sin(k * 1.57f) * .13f * s, -cl * .85f), new Vector3(0, 0, k * 1.57f - Mathf.Pi / 2));
        }
        else
        {
            float wl = (Def.Boss ? 1.3f : .85f) * s;
            Add(Gfx.Blade(wl, .08f * s, .025f * s), steel, rh + new Vector3(0, 0, -.12f * s));
            Add(new BoxMesh { Size = new Vector3(.28f, .05f, .05f) * s }, leather, rh + new Vector3(0, 0, -.08f * s));
        }
    }
    // ------------------------------------------------------------------ animated monster models (assets/models/monsters, CC0)
    Node3D? _mdl; AnimationPlayer? _mdlAp; string _aIdle = "", _aMove = "", _aAtk = "", _aHit = "", _aDie = "", _aCur = ""; int _aSerial = -1, _aSerialHit = -1, _swingSerial, _hitSerial;
    static readonly Dictionary<string, PackedScene?> _models = new(); public static bool LogModels;
    /// <summary>Per model file: its rest bounds and its clip picks (idle, move, walk, attack, hit, death); the same for every copy.</summary>
    static readonly Dictionary<string, (Aabb box, bool any)> _mdlBox = new(); static readonly Dictionary<string, string[]> _mdlClips = new();
    /// <summary>Loads Def.Model, scales it to Def.H metres, turns it to face forward (-Z), gives it its own materials (hit flash, status tint) and finds its clips.</summary>
    bool BuildModel(Color col)
    {
        string path = KayKitLook.ChibiMonster(Def.Model) ?? $"res://assets/models/monsters/{Def.Model}.glb";   // chibi toy remake (tools/kaykit/kk_creatures.py) when look.json kaykitMonsters.chibi
        if (!_models.TryGetValue(path, out var ps)) _models[path] = ps = ResourceLoader.Exists(path) ? GD.Load<PackedScene>(path) : null;
        if (ps == null) { GD.PushWarning($"[ENEMY] model missing: {path}"); return false; }
        var inst = ps.Instantiate<Node3D>(); _mdl = new Node3D { Name = "Model" }; _mdl.AddChild(inst); _body.AddChild(_mdl);
        // size: measure the meshes at rest (in the model's own space), scale to the wanted height, stand on the ground (once per model file:
        // every copy of a PackedScene has the same rest bounds, and the walk over every mesh was a fair part of a spawn)
        if (!_mdlBox.TryGetValue(path, out var bx))
        {
            var bb = new Aabb(); bool hit = false;
            foreach (var n in inst.FindChildren("*", "MeshInstance3D", true, false))
            {
                if (n is not MeshInstance3D mi) continue;
                var xf = Transform3D.Identity; Node? c = mi; while (c != null && c != inst) { if (c is Node3D n3) xf = n3.Transform * xf; c = c.GetParent(); }
                var tb = xf * mi.GetAabb(); bb = hit ? bb.Merge(tb) : tb; hit = true;
            }
            _mdlBox[path] = bx = (bb, hit);
        }
        var (box, any) = bx;
        float want = (Def.H > 0 ? Def.H : 1.6f) * _scale, k = any && box.Size.Y > .01f ? want / box.Size.Y : 1f;
        if (Def.Size > 0) k *= Def.Size;   // per-monster correction (data/enemies.json "size") where the model's bounds mislead
        if (LogModels) GD.Print($"[MODEL] {Type}: bounds {box.Size.X:0.00} x {box.Size.Y:0.00} x {box.Size.Z:0.00}, scale {k:0.000}");
        _mdl.Scale = Vector3.One * k; _mdl.Rotation = new Vector3(0, Mathf.Pi, 0);   // glTF faces +Z, our monsters face -Z
        _mdl.Position = new Vector3(0, -(any ? box.Position.Y : 0) * k + Def.Lift, 0);
        // shared materials of this look (MatCache: one per source material, tint and glow, for every monster of the kind), registered as
        // tint slots for the hit flash and status tint; tint / the Shadow realm colour the model
        Color? tint = Def.Tint != "" ? Color.FromHtml(Def.Tint) : Realm_() == 1 ? new Color(.85f, .78f, 1f) : null;
        bool emis = Def.Emissive; string tag = "enemy|" + (tint is { } tg ? MatCache.Hex(tg) : "-") + (emis ? "|e" : "");
        foreach (var n in inst.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (n is not MeshInstance3D mi || mi.Mesh == null) continue;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                if (mi.GetActiveMaterial(s) is not BaseMaterial3D m0) continue;
                if (KayKitLook.Monster(m0.ResourceName) is { } kk)   // "KayKit, made darker": flat matte colour instead of the scanned texture
                {
                    var km = MatCache.Variant(kk, tag, d =>
                    {
                        var kc = tint is { } tk ? d.AlbedoColor * tk : d.AlbedoColor;
                        if (emis) { d.EmissionEnabled = true; d.Emission = (tint ?? kc).Darkened(.2f); d.EmissionEnergyMultiplier = .7f; }
                        d.AlbedoColor = kc;
                    });
                    mi.SetSurfaceOverrideMaterial(s, km); SlotAdd(mi, s, km);
                    continue;
                }
                var gsrc = GothicMats.For(m0.ResourceName);   // gothic creatures (tools/blender_gothic/creatures.py): shared realistic material on their UVs
                bool pix = m0.ResourceName == "KK_Creature";
                var m = MatCache.Variant((BaseMaterial3D)(gsrc ?? m0), tag + (gsrc != null ? "|g" : "") + (pix ? "|px" : ""), d =>
                {
                    var c = tint is { } tc ? d.AlbedoColor * tc : d.AlbedoColor;
                    if (gsrc != null) { d.Uv1Triplanar = false; d.Uv1Scale = new Vector3(3f, 3f, 1f); }
                    if (pix) d.TextureFilter = BaseMaterial3D.TextureFilterEnum.NearestWithMipmaps;   // blocky mobs: crisp pixel atlas
                    if (emis) { d.EmissionEnabled = true; d.Emission = (tint ?? c).Darkened(.2f); d.EmissionEnergyMultiplier = .7f; }
                    d.AlbedoColor = c;
                });
                mi.SetSurfaceOverrideMaterial(s, m);
                if (m is StandardMaterial3D) SlotAdd(mi, s, m);
            }
        }
        _mdlAp = inst.FindChild("AnimationPlayer", true, false) as AnimationPlayer;
        if (_mdlAp != null)
        {
            if (!_mdlClips.TryGetValue(path, out var cl))
            {   // the clip picks, once per model file (a fresh copy's clip list; the made walk is added after, EnemyGait.cs)
                var names = new List<string>(); foreach (var x in _mdlAp.GetAnimationList()) names.Add(x.ToString());
                static string Bare(string nm) => nm.Contains('|') ? nm[(nm.LastIndexOf('|') + 1)..] : nm;
                string Pick(params string[] keys)
                {   // an exact clip name first ("Idle" must not pick "Idle_HitReact_Left"), then the first name containing the key
                    foreach (var key in keys) foreach (var nm in names) if (Bare(nm).Equals(key, System.StringComparison.OrdinalIgnoreCase)) return nm;
                    foreach (var key in keys) foreach (var nm in names) if (Bare(nm).Contains(key, System.StringComparison.OrdinalIgnoreCase)) return nm;
                    return "";
                }
                // (the dragon model has only a flying loop). 2026-12-05 ("most mobs are missing a walk animation"): the move pick had slipped
                // into a comment, so no model monster ever moved its legs
                _mdlClips[path] = cl = new[] { Pick("Flying_Idle", "Idle", "Flying"), Pick("Run", "Gallop", "Fast_Flying", "Flying", "Walk"), Pick("Walk"),
                    Pick("Attack", "Bite_Front", "Weapon", "Punch", "Headbutt"), Pick("HitRecieve", "HitReact", "Hit"), Pick("Death") };
            }
            _aIdle = cl[0]; _aMove = cl[1]; _aWalk = cl[2]; _aAtk = cl[3]; _aHit = cl[4]; _aDie = cl[5];
            foreach (var nm in new[] { _aIdle, _aMove }) if (nm != "" && _mdlAp.GetAnimation(nm) is { } a) a.LoopMode = Animation.LoopModeEnum.Linear;
            SetupGait(path, any ? box.Size.Y * k : want);   // walk (own or made from the run), natural speeds, the root layer (EnemyGait.cs)
            if (_aIdle != "") _mdlAp.Play(_aIdle, 0); _aCur = _aIdle;
        }
        return true;
    }
    /// <summary>For the monster sheet tool: hold a clip (idle, move, attack, hit, death) at a fraction of its length.</summary>
    public bool ModelPose(string role, float frac)
    {
        EnsureBody(); if (_mdlAp == null) return false; string n = role switch { "move" => _aMove, "attack" => _aAtk, "hit" => _aHit, "death" => _aDie, _ => _aIdle }; if (n == "") n = _aIdle; if (n == "") return false;
        _mdlAp.ProcessMode = ProcessModeEnum.Always; _mdlAp.Play(n, 0); _mdlAp.Seek(_mdlAp.GetAnimation(n).Length * frac, true); _mdlAp.Pause(); return true;
    }
    public bool HasModel { get { EnsureBody(); return _mdl != null; } }
    /// <summary>Hunting a hero right now (chasing, winding up or recovering from a blow).</summary>
    public bool Hunting => _state == State.Chase || _state == State.Wind || _state == State.Recover || _state == State.Breath || _state == State.Strike;
    /// <summary>Who it is hunting right now (the hero, a friend's hero or a pet), null when not hunting (Pet.cs: a pet defends its master).</summary>
    public Node3D? Quarry => Hunting && _hero != null && IsInstanceValid(_hero) ? _hero : null;
    /// <summary>The model's clip from the AI state: attack through the wind-up (stretched to it), flinch, death, move or idle.</summary>
    float _blowHold; string _aAtkNow = "";
    void AnimateModel()
    {
        if (_cm != null) { AnimateCreature(); return; }   // procedural animals animate themselves from our state (EnemyCreature.cs)
        var ap = _mdlAp; if (ap == null) return;
        string want; float speed = 1f; bool restart = false; float hs = new Vector2(Velocity.X, Velocity.Z).Length(), dt = (float)GetPhysicsProcessDeltaTime();
        bool moving = GaitPick(hs, dt, out var gait, out float gaitRate); GaitLayerLod(dt);   // walk / run by the smoothed ground speed (EnemyGait.cs)
        if (_state == State.Dead) want = _aDie;
        else if (_state == State.Wind && _aAtk != "")
        {
            want = _aAtkNow = KaModelClip(); if (_aSerial != _swingSerial) { _aSerial = _swingSerial; restart = true; }   // (the kit attack's own clip on this model, EnemyKit.cs)
            speed = Mathf.Clamp((float)ap.GetAnimation(want).Length * .5f / Mathf.Max(.15f, WindTotal), .5f, 3f);   // the bite or blow lands as the wind-up ends
        }
        else if (_state == State.Stagger && _aHit != "") { want = _aHit; if (_aSerialHit != _hitSerial) { _aSerialHit = _hitSerial; restart = true; } }
        else
        {
            // let the blow play out, but never longer than the clip needs at its rate (+.4 s): a held blow that does not advance (a stalled
            // mixer, a zero rate) stood a Wraith in its last Attack frame for 20 s (round 12); after it, idle (a ghost's hover) or the gait
            bool blow = (_aCur == _aAtk || _aCur == _aAtkNow || _aCur == _aHit) && ap.IsPlaying() && ap.CurrentAnimationPosition < ap.CurrentAnimationLength * .95f && hs < .4f;
            _blowHold = blow ? _blowHold + dt : 0f;
            if (blow && _blowHold < ap.CurrentAnimationLength / Mathf.Max(.25f, Mathf.Abs(ap.SpeedScale)) + .4f) return;
            if (moving) { want = gait; speed = gaitRate; }   // the rate keeps the feet on the ground: speed / the clip's natural speed
            else want = _aIdle != "" ? _aIdle : _aMove;   // (no idle clip: the move loop rather than a held last attack frame)
        }
        if (want == "") return;
        if (want != _aCur || restart)
        {   // walk <-> run keeps the stride phase (the new loop starts on the same foot); other changes blend over data/mobanim.json blend
            bool loco = _aCur != "" && want != _aCur && (_aCur == _aWalk || _aCur == _aRun) && (want == _aWalk || want == _aRun);
            float ph = loco && ap.IsPlaying() ? (float)(ap.CurrentAnimationPosition / Mathf.Max(.01, ap.CurrentAnimationLength)) : -1f;
            ap.Play(want, restart ? .05f : GF("blend", .2f)); if (restart) ap.Seek(0, true); else if (ph >= 0) ap.Seek(ph * ap.GetAnimation(want).Length, false);
            _aCur = want;
        }
        ap.SpeedScale = speed;
    }

    void BakeParts()
    {
        var groups = new Dictionary<(Node3D, Material), SurfaceTool>();
        foreach (var (p, m, mat, t) in _parts) { if (!groups.TryGetValue((p, mat), out var st)) groups[(p, mat)] = st = new SurfaceTool(); st.AppendFrom(m, 0, t); }
        foreach (var kv in groups)
        {
            var mi = new MeshInstance3D { Mesh = kv.Value.Commit(), MaterialOverride = kv.Key.Item2 }; kv.Key.Item1.AddChild(mi);
            if (kv.Key.Item2 is BaseMaterial3D bm && _tintMats.Contains(bm)) SlotAdd(mi, -1, bm);   // a body colour (Mat): tinted, flashed and faded
        }
        _parts.Clear(); _tintMats.Clear();
    }

    /// <summary>Four-legged body: torso, head, eyes, four swinging legs, plus deer antlers, rabbit ears or boar tusks.</summary>
    void BuildQuad(float r, StandardMaterial3D main, StandardMaterial3D dark, StandardMaterial3D glow, Color col)
    {
        string look = Def.Look; bool wild = look != "";
        float legK = LegK();
        float hipY = r * 0.75f * legK, dy = hipY - r * 0.75f;                                       // lift the body to sit on the legs
        // (Def.Emissive: main was made glowing in its own colour, BuildShape; a shared material is never changed here)
        var eye = wild && !Def.Emissive ? Mat(new Color(0.05f, 0.04f, 0.04f)) : glow;
        float bodyL = look == "rabbit" ? 2.2f : look == "boar" ? 2.8f : 3.2f, bodyH = look == "boar" ? 1.7f : 1.4f;
        // rounded body: a horizontal capsule torso with a deeper chest, neck, skull, tapered snout and nose, ears, tail
        bool canine = look == "" ; float by = r * 1.1f + dy, bw = r * .68f * (bodyH / 1.4f);
        Add(new CapsuleMesh { Radius = bw, Height = r * bodyL, RadialSegments = 12, Rings = 4 }, main, new Vector3(0, by, 0), new Vector3(Mathf.Pi / 2, 0, 0), null, new Vector3(.95f, 1f, 1.05f));
        Add(new SphereMesh { Radius = bw * 1.08f, Height = bw * 2.3f, RadialSegments = 12, Rings = 6 }, main, new Vector3(0, by + r * .05f, -r * bodyL * .28f));
        float headY = r * 1.55f + dy + (look == "deer" ? r * 0.9f : 0), headZ = -r * (bodyL * 0.5f + 0.25f);
        var neckFrom = new Vector3(0, by + r * .15f, -r * bodyL * .38f); var neckTo = new Vector3(0, headY - r * .1f, headZ + r * .15f); var nd = neckTo - neckFrom;
        _parts.Add((_body, new CylinderMesh { TopRadius = r * .28f, BottomRadius = r * .42f, Height = nd.Length() + r * .2f, RadialSegments = 10 }, main,
            new Transform3D(Basis.LookingAt(nd.Normalized(), Vector3.Right) * Basis.FromEuler(new Vector3(-Mathf.Pi / 2, 0, 0)), (neckFrom + neckTo) / 2)));
        Add(new SphereMesh { Radius = r * .42f, Height = r * .84f, RadialSegments = 12, Rings = 6 }, main, new Vector3(0, headY, headZ), null, null, new Vector3(1f, .9f, 1.1f));
        float snL = r * (look == "rabbit" ? .25f : look == "boar" ? .5f : look == "deer" ? .55f : .7f);
        Add(new CylinderMesh { TopRadius = r * .12f, BottomRadius = r * .26f, Height = snL, RadialSegments = 10 }, canine ? dark : main, new Vector3(0, headY - r * .12f, headZ - r * .35f - snL / 2), new Vector3(-Mathf.Pi / 2, 0, 0));
        Add(new SphereMesh { Radius = r * .11f, Height = r * .18f, RadialSegments = 8, Rings = 4 }, Mat(new Color(.08f, .06f, .06f)), new Vector3(0, headY - r * .06f, headZ - r * .35f - snL));
        foreach (float sx in new[] { -1f, 1f })
        {
            Add(new SphereMesh { Radius = r * .09f, Height = r * .18f, RadialSegments = 6, Rings = 3 }, eye, new Vector3(sx * r * .25f, headY + r * .1f, headZ - r * .36f));
            if (canine) Add(new CylinderMesh { TopRadius = 0, BottomRadius = r * .17f, Height = r * .5f, RadialSegments = 4 }, dark, new Vector3(sx * r * .24f, headY + r * .45f, headZ + r * .08f), new Vector3(.15f, 0, -sx * .25f));
            if (look == "deer") Add(new SphereMesh { Radius = r * .16f, Height = r * .5f, RadialSegments = 6, Rings = 3 }, main, new Vector3(sx * r * .38f, headY + r * .3f, headZ + r * .12f), new Vector3(0, 0, -sx * 1.1f));
        }
        if (canine)
        {
            // bushy tail and a dark ruff of fur along the spine
            Add(new SphereMesh { Radius = r * .22f, Height = r * 1.3f, RadialSegments = 8, Rings = 4 }, main, new Vector3(0, by + r * .2f, r * bodyL * .62f), new Vector3(-1.0f, 0, 0));
            for (int k = 0; k < 4; k++) Add(new SphereMesh { Radius = r * .22f, Height = r * .3f, RadialSegments = 8, Rings = 3 }, dark, new Vector3(0, by + bw * .8f, -r * bodyL * .32f + k * r * bodyL * .12f), new Vector3(.3f, 0, 0), null, new Vector3(.8f, .6f, 1.4f));
        }
        else if (look == "boar") Add(new CylinderMesh { TopRadius = r * .02f, BottomRadius = r * .06f, Height = r * .5f, RadialSegments = 4 }, dark, new Vector3(0, by + r * .2f, r * bodyL * .55f), new Vector3(-.9f, 0, 0));
        // legs on hip pivots (front-left/back-right swing together): thigh, shin, paw
        float lw = r * (look == "deer" ? 0.2f : 0.3f), ll = hipY;
        foreach (var (x, z) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
        {
            var hip = new Node3D { Position = new Vector3(x * r * 0.42f, hipY, z * r * bodyL * 0.36f) }; _body.AddChild(hip); _legs.Add(hip);
            bool hind = z > 0;
            Add(new CylinderMesh { TopRadius = lw * (hind ? .85f : .7f), BottomRadius = lw * .4f, Height = ll * .55f, RadialSegments = 8 }, main, new Vector3(0, -ll * .25f, hind ? lw * .2f : 0), new Vector3(hind ? .25f : 0, 0, 0), hip);
            Add(new CylinderMesh { TopRadius = lw * .4f, BottomRadius = lw * .32f, Height = ll * .55f, RadialSegments = 6 }, dark, new Vector3(0, -ll * .72f, 0), null, hip);
            Add(new SphereMesh { Radius = lw * .45f, Height = lw * .6f, RadialSegments = 6, Rings = 3 }, dark, new Vector3(0, -ll + lw * .2f, -lw * .15f), null, hip);
        }
        var light = Mat(col.Lightened(0.55f));
        switch (look)
        {
            case "deer":
                foreach (float s in new[] { -1f, 1f })
                {
                    var bone = Def.Emissive ? glow : Mat(new Color(0.85f, 0.78f, 0.62f));
                    Add(new BoxMesh { Size = new Vector3(r * .08f, r * 1.1f, r * .08f) }, bone, new Vector3(s * r * .28f, headY + r * .95f, headZ + r * .1f), new Vector3(0.2f, 0, s * 0.35f));
                    Add(new BoxMesh { Size = new Vector3(r * .07f, r * .6f, r * .07f) }, bone, new Vector3(s * r * .5f, headY + r * 1.15f, headZ - r * .1f), new Vector3(-0.5f, 0, s * 0.9f));
                    Add(new BoxMesh { Size = new Vector3(r * .07f, r * .55f, r * .07f) }, bone, new Vector3(s * r * .35f, headY + r * 1.45f, headZ + r * .25f), new Vector3(0.6f, 0, s * 0.2f));
                }
                Add(new BoxMesh { Size = new Vector3(r * .3f, r * .35f, r * .2f) }, light, new Vector3(0, r * 1.45f + dy, r * bodyL * .5f));   // white tail
                break;
            case "rabbit":
                foreach (float s in new[] { -1f, 1f }) Add(new BoxMesh { Size = new Vector3(r * .25f, r * 1.3f, r * .12f) }, main, new Vector3(s * r * .22f, headY + r * 1.0f, headZ + r * .2f), new Vector3(0.25f, 0, s * 0.15f));
                Add(new SphereMesh { Radius = r * .3f, Height = r * .6f, RadialSegments = 6, Rings = 3 }, light, new Vector3(0, r * 1.3f + dy, r * bodyL * .5f));
                break;
            case "boar":
                var tusk = Mat(new Color(0.95f, 0.92f, 0.82f));
                foreach (float s in new[] { -1f, 1f }) Add(new CylinderMesh { TopRadius = 0, BottomRadius = r * .07f, Height = r * .55f, RadialSegments = 5 }, tusk, new Vector3(s * r * .35f, headY - r * .15f, headZ - r * .55f), new Vector3(-0.5f, 0, s * 0.4f));
                Add(new BoxMesh { Size = new Vector3(r * .3f, r * .35f, r * bodyL * .8f) }, dark, new Vector3(0, r * 1.1f + dy + r * bodyH * .5f, 0));  // bristle ridge
                Add(new BoxMesh { Size = new Vector3(r * .5f, r * .4f, r * .2f) }, dark, new Vector3(0, headY - r * .15f, headZ - r * .6f));            // snout
                break;
        }
    }

    int Realm_() => Def.Realm;
    static Color DefaultColor(string type) => type switch
    {
        "bandit" => new Color(0.45f, 0.3f, 0.2f), "archer" => new Color(0.3f, 0.4f, 0.25f), "goblin" => new Color(0.35f, 0.6f, 0.25f), "brute" => new Color(0.6f, 0.45f, 0.3f),
        "skeleton" => new Color(0.85f, 0.82f, 0.7f), "wraith" => new Color(0.5f, 0.35f, 0.7f), "revenant" => new Color(0.3f, 0.3f, 0.4f), "barrowKing" => new Color(0.5f, 0.55f, 0.6f),
        "warchief" => new Color(0.3f, 0.5f, 0.2f), "golem" => new Color(0.25f, 0.2f, 0.2f), "dragon" => new Color(0.45f, 0.15f, 0.12f), "clone" => new Color(0.4f, 0.2f, 0.7f),
        _ => new Color(0.5f, 0.5f, 0.5f),
    };

    // ------------------------------------------------------------------ public API
    int _staggerCount; float _staggerLean;
    public void Stun(float t) { ClearTele(); if (Dead) return; if (Duelist) { DuelParried(t); return; } _hitSerial++; if (Puppet) { if (DuelPeer == 0) Net.I?.SendEnemyStun(this, t); return; } _stun = Mathf.Max(_stun, t); if (_state != State.Sleep) _state = State.Stagger; }
    public void Ignite(float t, float dps) => Status.Add("burn", t / 3f, 1, dps);
    public void Slow(float t) => Status.Add("chill", t / 3f, 0, 0);
    public void Wake() { _sleepT = 0; if (Calm) return; if (Def.Flee && !Dead) { _state = State.Flee; return; } if (_evadeT > 0 && _state == State.Return) return; if (_state == State.Sleep || _state == State.Idle || _state == State.Return) { if (Overworld && !Puppet && Hp >= MaxHp - .5f) Rescale(false); _state = State.Chase; if (_state == State.Chase && Def.Kind == "dragon") Sfx.Play("roar"); } }

    // ------------------------------------------------------------------ defenses and statuses
    public readonly StatusSet Status = new();
    float LvlK => 1f + .04f * (Level - 1);
    public float ArmorNow => Mathf.Max(-20, Def.Armor * LvlK - Status.Shred);   // (floor -20: -50 before the x0.4 number scale)
    public float MrNow => Def.Mr * LvlK;
    public float ResPct(string type) => Def.Res != null && Def.Res.TryGetValue(type, out var r) ? r : 0;
    /// <summary>Final damage of a hit from the player: type bonus, the target's amplifiers, the player's weaken, execute, then armor/magic resist with penetration.</summary>
    public float Incoming(HitInfo h)
    {
        var TS = Game.TS; float raw = AttackerRaw(h) * Status.TakenMul;
        if (h.Remote) return Dmg.Mitigate(raw, h.Type, ArmorNow, MrNow, ResPct(h.Type), h.APen, h.APenP, h.MPen, h.MPenP);   // a friend's hit: their penetration came with it
        return h.IsPlayer && h.Attacker is not Pet ? Dmg.Mitigate(raw, h.Type, ArmorNow, MrNow, ResPct(h.Type), TS["armorPen"], TS["armorPenP"], TS["magicPen"], TS["magicPenP"]) : Dmg.Mitigate(raw, h.Type, ArmorNow, MrNow, ResPct(h.Type), 0, 0, 0, 0);
    }
    /// <summary>The attacker's side of the damage: our type bonus, weaken on us, execute and rage. The target's side (amplify, armour, resist) comes after.</summary>
    float AttackerRaw(HitInfo h)
    {
        float raw = h.Damage; var TS = Game.TS;
        if (h.IsPlayer && h.Attacker is not Pet)   // a pet's blow carries its own numbers, not the hero's bonuses
        {
            raw *= 1 + TS[h.Type + "P"] / 100f;
            if (Player.Instance != null) raw *= Player.Instance.Statuses.DealtMul;
            if (h.Execute > 0 && Hp < MaxHp * .35f) raw *= 1 + h.Execute / 100f;
            if (TS["rage"] > 0 && Player.Instance != null) raw *= 1 + (1 - Player.Instance.Hp / Mathf.Max(1, Game.D.MaxHp())) * .5f * TS["rage"];
        }
        return raw;
    }
    /// <summary>Every status this hit may cause, with our duration and strength bonuses already applied (sent with hits on puppets).</summary>
    List<(string id, float chance, float durMul, float pow)> BakedStatuses(HitInfo h)
    {
        var TS = Game.TS; var l = new List<(string, float, float, float)>(); float durMul = 1 + TS["statusP"] / 100f;
        if (h.Statuses != null) foreach (var (id, c, dm, pw) in h.Statuses) l.Add((id, c, dm * durMul, pw * (1 + TS[id + "P"] / 100f)));
        foreach (var sd in Dmg.Statuses) { float c = TS[sd.Id + "Chance"] / 100f; if (c > 0) l.Add((sd.Id, c, durMul, TS[sd.Id + "P"] / 100f)); }
        return l;
    }
    void ApplyStatuses(HitInfo h, float dealt)
    {
        var TS = Game.TS; float durMul = h.IsPlayer ? 1 + TS["statusP"] / 100f : 1;
        void Try(string id, float chance, float dm, float pow)
        {
            if (Def.Boss && (id == "freeze" || id == "stun" || id == "root")) return;
            if (GD.Randf() < chance) Status.Add(id, dm * durMul, pow * (h.IsPlayer ? 1 + TS[id + "P"] / 100f : 1), Mathf.Max(h.Damage, dealt));
        }
        if (h.Statuses != null) foreach (var (id, c, dm, pw) in h.Statuses) Try(id, c, dm, pw);
        if (h.IsPlayer) foreach (var sd in Dmg.Statuses) { float c = TS[sd.Id + "Chance"] / 100f; if (c > 0) Try(sd.Id, c, 1, 0); }   // passives like "bleedChance"
    }

    /// <summary>
    /// A hit on a puppet (a client's copy of a host enemy, or a duel stand-in): show the impact here at once,
    /// then send our side of the damage to whoever owns the target.
    /// </summary>
    void PuppetHit(HitInfo h)
    {
        if (DuelPeer != 0 && !Net.InLiveDuel) return;
        float est = Incoming(h); int dmg = Mathf.Max(1, Mathf.RoundToInt(est * (DuelPeer != 0 ? Net.PvpScale : 1f)));
        if (h.IsPlayer) { var D = Game.D; var p = Player.Instance; if (p != null && !p.Dead) { p.Hp = Mathf.Min(D.MaxHp(), p.Hp + dmg * (Game.TS["leech"] + h.Leech) / 100f * Player.HealIn); p.Mp = Mathf.Min(D.MaxMp(), p.Mp + DamageMath.ManaLeech(dmg)); } }
        _flash = .12f;
        if (!h.NoText) FloatText.Spawn(this, GlobalPosition + new Vector3(0, HeightM() + 0.3f, 0), h.Crit ? dmg + "!" : dmg.ToString(), h.Crit ? new Color(1, 0.82f, 0.3f) : h.Type != "physical" ? Dmg.TypeColor(h.Type) : Colors.White, h.Crit ? 1.25f : 1f);
        Fx.Burst(GlobalPosition + new Vector3(0, HeightM() * 0.6f, 0), h.Crit ? new Color(1, 0.8f, 0.2f) : new Color(1, 0.3f, 0.2f), h.Crit ? 12 : 6, 4f, 0.35f, 0.08f);
        var away = GlobalPosition - h.From; away.Y = 0; Feel.Load();
        if (away.LengthSquared() > 0.001f) _recoilDir = Basis.Inverse() * away.Normalized();
        _recoilK = Mathf.Clamp(h.Knock / 5f, 0.4f, 1.5f) * (h.Crit ? 1.3f : 1f); _recoilT = Feel.RecoilTime;
        Net.I?.SendEnemyHit(this, h, h.IsPlayer ? AttackerRaw(h) : h.Damage, Net.PackStatuses(h.IsPlayer ? BakedStatuses(h) : h.Statuses));
    }

    /// <summary>Stamps this enemy's damage type and on-hit statuses onto a hit against the player.</summary>
    public HitInfo OnHit(HitInfo h) { h.Type = Def.DmgType; h.Attacker ??= this; if (Def.OnHit != null) foreach (var kv in Def.OnHit) h.With(kv.Key, kv.Value); return h; }

    /// <summary>Every point of damage this monster has taken (blows and damage over time), whatever it healed meanwhile: dev checks
    /// read hits from this, since net health hides them on a boss that heals (Scarletta's rot wave heals her ~270 hp a second for 8 s).</summary>
    public float DamageTaken;
    public void TakeHit(HitInfo h)
    {
        if (Dead) return;
        using var _prof = Prof.Scope(Prof.EnemyHit);   // frame profiler part: a blow taken (numbers, statuses, knockback; a kill counts in fx.die too)
        _sleepT = 0;   // struck while asleep (perf: the sleep re-check): think again next tick
        if (IsDummy) { DummyHit(h); return; }   // a training dummy: counts the hit, never dies (TrainingDummy.cs)
        if (h.IsPlayer && !h.Remote) Targeting.NoteHostile(this);   // auto target "monsters you hit"
        if (h.IsPlayer && !h.Remote && h.Attacker is not Pet) Titles.OnHeroHit(this, h);   // raid title passives: Noonfire, Rime Touch (Titles.cs)
        if (Puppet) { PuppetHit(h); return; }
        // leashed and running home: evades every blow for a moment (MMO style), so it cannot be kited and farmed from its camp
        if (_evadeT > 0 && _state == State.Return) { if (!h.NoText) FloatText.Spawn(this, GlobalPosition + new Vector3(0, HeightM() + 0.3f, 0), "Evade", new Color(.75f, .75f, .8f), .8f); return; }
        if (h.Remote) _lastPeer = h.Peer; else if (h.IsPlayer) _lastPeer = Net.MyId;
        float dealt = Incoming(h); int dmg = Mathf.Max(1, Mathf.RoundToInt(dealt));
        if (Duelist && !DuelHit(h, ref dmg)) return;   // dodged, immune, or soaked by the Eclipse barrier
        if (Scarletta) ScarHitTaken(ref dmg);          // the Bloom counts it; broken, she takes more
        if (IsRaid) RaidHitTaken(ref dmg);             // exposed raid bosses take more (EnemyRaid.cs)
        Hp -= dmg; DamageTaken += dmg; _flash = 0.12f; NoteDamage(h, dmg);
        if (h.Attacker is Pet byPet && AggroHero == null && GD.Randf() < PetDb.R("aggroSwitchChance", .45f)) { PetFoe = byPet; _petAggroT = PetDb.R("aggroSwitchTime", 6f); _heroT = 0; }
        // stagger (decided here, on the host/owner): a big hit or crit cancels the wind-up; bosses only every Nth qualifying hit
        // poise (decided here, on the host/owner; EnemyStrike.cs): blows wear it down, a broken poise staggers it and cancels its swing
        if (h.IsPlayer && Hp > 0 && !Duelist && !Scarletta && !IsRaid && _state != State.Sleep) PoiseHit(h);
        if (h.IsPlayer && !h.Remote) Flag.Event($"hit {Def.N} Lv{Level} for {dmg}{(h.Crit ? " crit" : "")} {h.Type}, its hp {Mathf.Max(0, Hp):0}/{MaxHp:0}");
        if (h.IsPlayer && h.Attacker is not Pet) { var D = Game.D; var p = Player.Instance; if (p != null && !p.Dead) { p.Hp = Mathf.Min(D.MaxHp(), p.Hp + dmg * (Game.TS["leech"] + h.Leech) / 100f * Player.HealIn); p.Mp = Mathf.Min(D.MaxMp(), p.Mp + DamageMath.ManaLeech(dmg)); } }
        ApplyStatuses(h, dealt);
        var tc = Dmg.TypeColor(h.Type);
        if (!h.NoText) FloatText.Spawn(this, GlobalPosition + new Vector3(0, HeightM() + 0.3f, 0), h.Crit ? dmg + "!" : dmg.ToString(), h.Crit ? new Color(1, 0.82f, 0.3f) : h.Type != "physical" ? tc : h.Fire ? new Color(1, 0.7f, 0.4f) : Colors.White, h.Crit ? 1.25f : 1f);
        var away = GlobalPosition - h.From; away.Y = 0;
        if (away.LengthSquared() > 0.001f && !Def.Boss) _kb += away.Normalized() * h.Knock * 1.6f;
        if (h.Up > 0 && !Def.Boss && Def.Kind != "dragon") { _launch = h.Up; Stun(Mathf.Max(h.Stun, h.Up * .12f)); }
        KnockFlight(h, away);   // light foes: juggled in the air, tumbling on a finisher (EnemyCrowd.cs)
        if (h.Stun > 0 && !Def.Boss && Def.Kind != "dragon") Stun(h.Stun * 1f);
        else if (_state == State.Idle || _state == State.Sleep || _state == State.Return) { bool idle = _state == State.Idle; Wake(); if (idle) Alert(); }   // struck: the pack joins in
        Fx.Burst(GlobalPosition + new Vector3(0, HeightM() * 0.6f, 0), h.Crit ? new Color(1, 0.8f, 0.2f) : new Color(1, 0.3f, 0.2f), h.Crit ? 12 : 6, 4f, 0.35f, 0.08f);
        // recoil: the body jolts away from the hit and squashes, then springs back (local space, since the enemy node is yawed)
        Feel.Load();
        if (away.LengthSquared() > 0.001f) _recoilDir = Basis.Inverse() * away.Normalized();
        _recoilK = Mathf.Clamp(h.Knock / 5f, 0.4f, 1.5f) * (Def.Boss || Def.Kind == "dragon" ? Feel.RecoilBossMul : 1f) * (h.Crit ? 1.3f : 1f) * (_staggerLean > 0 ? 1.6f : 1f); _recoilT = Feel.RecoilTime * (_staggerLean > 0 ? 1.5f : 1f); _staggerLean = 0;
        if (h.IsPlayer && h.Attacker is Player && h.Kind is not ("light" or "combo" or "power")) Feel.HitStop(Feel.ForHit(h, Hp <= 0));
        if (away.LengthSquared() > 0.001f) Flinch(dmg);
        if (Hp <= 0) Die(h);
    }

    // ---- weighty reactions: directional flinch, tip-over death, kill flash
    float _flT, _flAmt, _flTwist, _killT; Vector3 _flAxis = Vector3.Right, _fallAxis = Vector3.Right; bool _dustDone;
    static StandardMaterial3D? _killMat;
    bool Flier => Def.Kind == "wraith" || (Def.Kind == "dragon" && _cm == null);   // (the procedural dragon topples like a beast)
    /// <summary>0.18 s lean + twist of the body away from the hit (4-14 deg by damage / max hp) and a short hit clip unless a swing is mid-way.</summary>
    void Flinch(int dmg)
    {
        if (_state == State.Dead) return;
        _flAxis = Vector3.Up.Cross(_recoilDir); if (_flAxis.LengthSquared() < .0001f) return; _flAxis = _flAxis.Normalized();
        _flAmt = Mathf.DegToRad(Mathf.Lerp(4f, 14f, Mathf.Clamp(dmg / Mathf.Max(1f, MaxHp) * 4f, 0, 1)));
        _flTwist = (GD.Randf() < .5f ? -1f : 1f) * _flAmt * .5f; _flT = .18f;
        bool swinging = _state == State.Wind || _state == State.Breath || _state == State.Strike;
        if (swinging || Hp <= 0 || _state == State.Stagger) return;
        if (_mdlAp != null && _aHit != "" && _aCur != _aAtk) { _mdlAp.Play(_aHit, .05f); _mdlAp.Seek(0, true); _aCur = _aHit; }
        else if (_av != null && !_av.Busy) _av.Play("hit", .05f);
    }
    void FlinchTick(float dt)
    {
        if (TumbleTick(dt)) return;   // thrown: head over heels (EnemyCrowd.cs)
        if (_flT <= 0) return;
        _flT = Mathf.Max(0, _flT - dt); float p = 1f - _flT / .18f, e = p < .25f ? p / .25f : (1f - p) / .75f; e *= e * (3 - 2 * e);
        _body.Quaternion = new Quaternion(_flAxis, _flAmt * e) * new Quaternion(Vector3.Up, _flTwist * e);
    }
    /// <summary>Brief white-gold body flash (crit hits); restores the rim overlay when it ends.</summary>
    public void Flash(float t) { if (_state == State.Dead || Duelist || Scarletta || IsRaid) return; _killT = t; KillFlash(true); }
    void KillFlash(bool on)
    {
        _killMat ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(1f, .97f, .85f, .85f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha };
        void Walk(Node n) { foreach (var c in n.GetChildren()) { if (c is GeometryInstance3D g) g.MaterialOverlay = on ? _killMat : CharRim.Mat; Walk(c); } }
        Walk(_body);
    }

    void Die(HitInfo? h)
    {
        using var _prof = Prof.Scope(Prof.EnemyDie);   // frame profiler part: a kill (rewards, drops, quests, effects)
        _fallAxis = Vector3.Up.Cross(_recoilDir); _fallAxis = _fallAxis.LengthSquared() < .0001f ? Vector3.Right : _fallAxis.Normalized(); _dustDone = false; _flT = 0;
        if (h != null && !Duelist && !Scarletta && !IsRaid) { _killT = .08f; KillFlash(true); }
        ClearTele(); _state = State.Dead; _deadT = 0; CollisionLayer = 0; CollisionMask = 1; _label.Visible = false; if (_aura != null) _aura.Visible = false;
        if (CurrentBoss == this) CurrentBoss = null;
        var D = Game.D; var p = Player.Instance;
        // shared overworld kill in multiplayer: the host pays the killer and their party (experience, quests, materials, loot by party rules)
        bool shared = Net.IsHost && NetIdx >= 0 && !Arena && !FromDungeon;
        // party dungeon: the member running the monsters pays everyone on the floor (Net.DunKill)
        bool dshared = FromDungeon && Dungeon.IsOwner && NetIdx >= 0, netKill = shared || dshared;
        if (dshared) RespawnTime = 1e9f;   // keep the dead body (hidden) so its index stays valid for friends who arrive later
        long killer = _lastPeer < 0 ? Net.MyId : _lastPeer;
        float lvlF = Level < D.Level - Tune.F("monsters.lowLevelGap", 4) ? Tune.F("monsters.lowLevelXp", .5f) : 1f;   // data/tuning.json "game.monsters"
        // level zone rewards (data/zones.json): xp / gold multipliers, loot bonus and item chance; pack leaders pay more
        float zXp = 1f, zGold = 1f, zLoot = 0f, zItem = 0f;
        if (Overworld && Zones.At(_home.X, _home.Z) is { } zn) { zXp = zn.XpMul; zGold = zn.GoldMul; zLoot = zn.LootBonus; zItem = zn.ItemChance; }
        if (Leader) { zXp *= Zones.LeaderReward; zGold *= Zones.LeaderReward; zLoot += 1f; zItem += Zones.LeaderItemChance; }
        int xp = Mathf.RoundToInt(Def.Xp * (1 + Tune.F("monsters.xpPerLevel", .12f) * (Level - 1)) * Tune.F("monsters.xpMul", 1f) * (netKill ? 1f : lvlF) * (Summoned ? Tune.F("monsters.summonedXp", .3f) : 1f) * _xpMul * zXp);
        if (DefOverride != null || Arena) xp = 0;   // no experience from Wave Survival or the Shadow Duel
        Fx.Burst(GlobalPosition + Vector3.Up, Def.Kind == "wraith" ? new Color(0.7f, 0.4f, 1f) : new Color(0.8f, 0.2f, 0.2f), 16, 5f, 0.6f, 0.12f, -6f, "magic");
        var mats = new System.Text.StringBuilder();
        bool noDrops = Arenas.NoDrops(this);   // Wave Survival pays valor only
        if (Def.Drops != null && !Summoned && !noDrops)
            foreach (var kv in Def.Drops)
            {
                int lo = kv.Value.Length > 0 ? kv.Value[0] : 1, hi = kv.Value.Length > 1 ? kv.Value[1] : lo, n = GD.RandRange(lo, hi);
                if (netKill) mats.Append(kv.Key).Append(':').Append(n).Append(';'); else GatherDb.Give(kv.Key, n, GlobalPosition);
            }
        if (!Summoned && !noDrops && DefOverride == null && !Arena) BlockDrops.Roll(this, netKill, mats);   // F-44: building blocks instead of mining on the online server (data/blockdrops.json)
        if (!netKill && !Summoned && !noDrops && DefOverride == null && !Arena) Farm.MobSeeds(GlobalPosition);   // A-24: now and then a seed (data/farm.json seedDrops.mobs)
        if (!Summoned && !noDrops && DefOverride == null && !Arena && TriggerRunes.RollDrop(Def.Boss) is { } trig) { if (netKill) mats.Append(trig).Append(":1;"); else GatherDb.Give(trig, 1, GlobalPosition); }   // now and then a trigger rune (data/runes_trigger.json loot)
        if (killer == Net.MyId && h is { IsPlayer: true, Remote: false } && p != null) p.RuneEvent("kill");   // "when you slay a foe" trigger runes (TriggerRunes.cs)
        bool lootable = !Summoned && DefOverride == null && !Def.NoLoot && !noDrops;
        int gold = Mathf.RoundToInt(GD.RandRange(Tune.F("monsters.goldMin", 2) + Level * Tune.F("monsters.goldMinPerLevel", 1), Tune.F("monsters.goldMax", 6) + Level * Tune.F("monsters.goldMaxPerLevel", 2)) * (Def.Boss ? Tune.F("monsters.bossGoldMul", 12) : 1) * Tune.F("monsters.goldMul", 1) * zGold);
        float chance = Def.Boss ? 1f : Mathf.Min(1f, Tune.F("monsters.itemChance", .2f) + (Def.Realm == 1 ? Tune.F("monsters.shadowItemChance", .06f) : 0f) + Tune.F("monsters.upgradeItemChance", .06f) * UpgradeCount() + zItem), bonus = (Def.Boss ? Tune.F("monsters.bossLootBonus", 2) : 0) + (Def.Realm == 1 ? Tune.F("monsters.shadowLootBonus", 1) : 0) + _lootBonus + zLoot;
        if (dshared) { Net.I!.DunKill(this, xp, killer, mats.ToString(), lootable, gold, chance, bonus, Def.Boss ? Tune.F("monsters.bossPotionChance", .6f) : Tune.F("monsters.potionChance", .07f)); lootable = false; }
        else if (shared) Net.I!.KillRewards(this, xp, killer, mats.ToString());
        else { D.Kills++; if (xp > 0 && p != null) p.AddXp(xp, GlobalPosition); }
        if (lootable)
        {
            if (shared)
            {
                Net.I!.DropLoot(GlobalPosition, Level, chance, bonus, gold, Def.Boss ? Tune.F("monsters.bossPotionChance", .6f) : Tune.F("monsters.potionChance", .07f), killer);
                if (Def.Boss) { Net.I.DropLoot(GlobalPosition, Level, 1f, 3f, 0, 0f, killer); Net.I.DropLoot(GlobalPosition, Level, .6f, 2f, 0, 0f, killer); }
            }
            else
            {
                Loot.DropFrom(GlobalPosition, Level, chance, bonus, gold, Def.Boss ? Tune.F("monsters.bossPotionChance", .6f) : Tune.F("monsters.potionChance", .07f));
                if (Def.Boss) { Loot.DropFrom(GlobalPosition + new Vector3(1, 0, 1), Level, 1f, 3f, 0, 0f); Loot.DropFrom(GlobalPosition + new Vector3(-1, 0, -1), Level, .6f, 2f, 0, 0f); }
                CorgiWorld.Killed(this);   // now and then a bone from a hunted animal (corgi treats, CorgiWorld.cs)
                if (FromDungeon || ShadowRealm.InZone(GlobalPosition)) LootTables.TrySetDrop(GlobalPosition, Level, UpgradeCount() > 0, Def.Boss);   // set gear: deep floors only
            }
        }
        _lastPeer = -1;
        PetWorld.OnKill(this, xp);   // the companion nearby learns from the fight
        if (h != null && h.IsPlayer && !h.Remote && h.Attacker is not Pet) Titles.OnKill(this);   // Cinderheart: our kill bursts into flame (Titles.cs)
        if (h != null && h.IsPlayer && !h.Remote && h.Attacker is not Pet && !noDrops && DefOverride == null) LifeSkills.Hunted(this);   // hunting XP and skinning perks (LifeSkillsHooks.cs)
        if (IsShade) ShadeDrops();   // our own drops (friends roll theirs when their copy falls)
        if (Arena) Arenas.OnEnemyDown(this);
        else if (!netKill) Quests.OnKill(Type, Def.Realm, Def.Boss);
        if (!Arena && !netKill && !Summoned && !Def.NoLoot && !noDrops) Spellcraft.OnKill(GlobalPosition, Def.Boss, UpgradeCount() > 0);   // spell cards (shared kills: Net.LocalKill)
        if (Def.Boss) { Ui.Banner(Def.N, "has fallen"); Sfx.Play("level"); if (FromDungeon) Dungeon.OnBossDown(this); }
        if (PackId > 0 && Overworld && !Def.Boss && !Ambusher) RespawnTime = Zones.RespawnRoll() * Threat.RespawnMul;   // packs refill quickly (zones.json rules.respawn)
        else if (!Arena && !Summoned && !FromDungeon && !Ambusher && RespawnTime <= 0) RespawnTime = (Def.Boss ? Tune.F("monsters.bossRespawn", 600) : Tune.F("monsters.respawn", 260)) * Threat.RespawnMul;   // the land refills faster the longer you play
        if (Overworld && !Ambusher && !Def.Boss) RespawnTime = SpawnRules.RespawnDelay(this, RespawnTime);   // no instant refill; slower by day (SpawnRules.cs)
        Game.Save();
    }

    void Respawn()
    {
        Hp = MaxHp; Rescale(false); GlobalPosition = _home; ResetPhysicsInterpolation(); _state = Def.Kind == "dragon" ? State.Sleep : State.Idle; _deadT = 0; _stun = 0; Status.Clear();
        CollisionLayer = 2; CollisionMask = 1 | 2; _label.Visible = true; _body.Visible = true; _body.Rotation = Vector3.Zero; Velocity = Vector3.Zero; _flT = 0; if (_killT > 0) { _killT = 0; KillFlash(false); }
        _body.Position = Vector3.Zero; _body.Scale = Vector3.One; PaintReset();
        _tk = (-1, 0, default); BodyRun(true);
    }

    // ---- performance (data/perf.json enemies; the frame-time bench, tools/perf.ps1)
    /// <summary>Dev checks that film monsters (MobAnimCheck): every monster thinks, moves and animates every tick, whatever the camera does.</summary>
    public static bool NoLod;
    float _sleepT, _sleepDist, _lodAcc; int _lodN; bool _sleepBin, _asleep, _bodyRun = true, _dotDied; System.Action<string, float, Color>? _dotCb;
    /// <summary>The tint last written to the materials (flash 1/0, wind-up red, status tint): -1 = write again.</summary>
    (int f, float w, Color st) _tk = (-1, 0, default);
    /// <summary>The drawn body's processing (animation players, skeletons, character model) on or off; set only on a change.</summary>
    void BodyRun(bool on)
    {
        if (on == _bodyRun || _body == null || !IsInstanceValid(_body)) return;
        _bodyRun = on; _body.ProcessMode = on ? ProcessModeEnum.Inherit : ProcessModeEnum.Disabled;
    }
    // ---- the registry: every monster in the "enemies" group, without asking the engine for the group (GetNodesInGroup built a new
    // engine array of ~300 nodes on every call, and projectiles, targeting, the hero and the HUD called it many times a tick)
    static readonly List<Enemy> _all = new(); static Enemy[] _snap = System.Array.Empty<Enemy>(); static bool _snapDirty; bool _reg;
    /// <summary>The monsters now in the tree (the "enemies" group, same members). A snapshot array: safe to iterate while monsters spawn or die.</summary>
    public static Enemy[] All { get { if (_snapDirty) { _snap = _all.ToArray(); _snapDirty = false; } return _snap; } }
    public override void _EnterTree() { if (_reg && !_all.Contains(this)) { _all.Add(this); _snapDirty = true; } }
    public override void _ExitTree() { if (_all.Remove(this)) _snapDirty = true; }
    float _shT; bool _shOff; List<GeometryInstance3D>? _shMeshes;
    /// <summary>
    /// A monster farther than enemies.shadowFar from the camera casts no shadow (data/perf.json): a soft few-pixel blob that cost every
    /// body part a draw in each of the sun's shadow splits. Checked twice a second; the meshes are listed once per body.
    /// </summary>
    void ShadowLod(float dt)
    {
        if ((_shT -= dt) > 0 || _body == null || !IsInstanceValid(_body)) return; _shT = .4f + GD.Randf() * .2f;
        float far = PerfCfg.F("enemies.shadowFar", 45f); if (far <= 0) return;
        var cam = GetViewport()?.GetCamera3D(); if (cam == null) return;
        float d2 = cam.GlobalPosition.DistanceSquaredTo(GlobalPosition);
        bool off = (d2 > far * far || SmallNoShadow(d2)) && !Def.Boss;   // (and a small one past monsterLod.smallShadow, EnemyLod.cs)
        if (off == _shOff && _shMeshes != null) return;
        if (_shMeshes == null || _shMeshes.Count > 0 && !IsInstanceValid(_shMeshes[0]) || (_shMeshes.Count > 0 && !_body.IsAncestorOf(_shMeshes[0])))
        {   // (re)list the body's meshes and remember which cast shadows to begin with
            _shMeshes = new(); foreach (var n in _body.FindChildren("*", "GeometryInstance3D", true, false)) if (n is GeometryInstance3D g && g.CastShadow != GeometryInstance3D.ShadowCastingSetting.Off) _shMeshes.Add(g);
            _shOff = false;
        }
        if (off == _shOff) return; _shOff = off;
        foreach (var g in _shMeshes) if (IsInstanceValid(g)) g.CastShadow = off ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.On;
    }
    Godot.Collections.Array<Rid>? _selfEx;
    /// <summary>The ray-exclude list holding only this body, made once (each new Array crossed into the engine on every ray).</summary>
    Godot.Collections.Array<Rid> SelfEx() => _selfEx ??= new Godot.Collections.Array<Rid> { GetRid() };
    // ---- rays without garbage (round 24 [ALLOC]: enemies were the largest allocator, 100 MB a minute, every GC a blocking gen-1 one).
    // PhysicsRayQueryParameters3D.Create made a new engine object (a finalizer: promoted to gen 1) for every ray of every monster; one
    // query is shared and every field it depends on is set on each call. The result dictionary is disposed by the caller (using), so
    // it never waits for the finalizer either.
    static PhysicsRayQueryParameters3D? _rayQ; static Enemy? _rayQOwner;
    internal static readonly Variant KCollider = "collider", KNormal = "normal", KPosition = "position";
    static readonly StringName SnBlocks = "blocks";
    /// <summary>A ray against the given layers, this body left out. Dispose the result (using var hit = Ray(...)).</summary>
    Godot.Collections.Dictionary Ray(Vector3 from, Vector3 to, uint mask)
    {
        var q = _rayQ ??= new PhysicsRayQueryParameters3D();
        q.From = from; q.To = to; q.CollisionMask = mask; q.CollideWithBodies = true; q.CollideWithAreas = false; q.HitFromInside = false; q.HitBackFaces = true;
        if (_rayQOwner != this || !IsInstanceValid(_rayQOwner)) { q.Exclude = SelfEx(); _rayQOwner = this; }   // (the exclude list is only re-sent for another monster)
        return GetWorld3D().DirectSpaceState.IntersectRay(q);
    }
    /// <summary>Does a ray against the given layers (this body left out) hit anything?</summary>
    bool RayHits(Vector3 from, Vector3 to, uint mask) { using var hit = Ray(from, to, mask); return hit.Count > 0; }
    static ulong _camFrame; static Camera3D? _cam;
    /// <summary>
    /// Out of the picture: neither its feet, middle nor head fall within the camera's real view widened by enemies.viewMargin (1.35 = a third
    /// past each screen edge), and it is more than 4 m from the camera. A monster anywhere on screen, or just off its edge, never counts.
    /// No camera: never off view.
    /// </summary>
    bool OffView()
    {
        ulong f = Engine.GetPhysicsFrames();
        if (f != _camFrame) { _camFrame = f; _cam = GetViewport()?.GetCamera3D(); }
        if (_cam == null || !IsInstanceValid(_cam)) return false;
        var p = GlobalPosition; if (p.DistanceSquaredTo(_cam.GlobalPosition) < 16f) return false;
        float m = PerfCfg.F("enemies.viewMargin", 1.35f), h = HeightM();
        return !Targeting.OnScreen(_cam, p, out _, m) && !Targeting.OnScreen(_cam, p + Vector3.Up * h * .5f, out _, m) && !Targeting.OnScreen(_cam, p + Vector3.Up * h, out _, m);
    }

    // ------------------------------------------------------------------ AI
    public override void _PhysicsProcess(double delta)
    {
        using var _prof = Prof.Scope(Prof.Enemies);   // frame profiler: all enemies summed (Prof.cs)
        float dt = (float)delta; _physFrame = Engine.GetPhysicsFrames();   // (the stall watch, EnemyLod.cs)
        if (PetBody) { PetBodyTick(dt); return; }
        if (IsDummy) { DummyTick(dt); return; }   // a training dummy: no AI, never dies (TrainingDummy.cs)
        // asleep for distance or the active cap (below): look again only every enemies.sleepCheck s (data/perf.json). The bench found ~300
        // overworld monsters each paying the realm, hero and distance checks every tick just to go back to sleep. It still counts itself
        // into the active-cap bins each tick (Zones.Culled), so the cap holds.
        if (_sleepT > 0) { _sleepT -= dt; if (_sleepBin) Zones.Culled(_sleepDist); return; }
        bool act =(AnyRealm || Def.Realm == ShadowRealm.RealmFor(GlobalPosition)) && TimeOk();   // 2026-12-05: the realm of the place it stands in (ShadowRealm.cs)   // (animals of the day or the night: EnemyCreature.cs)
        if (act != Active) { Active = act; Visible = act; if (!Dead) { CollisionLayer = act ? 2u : 0u; } }
        if (!Active) return;
        // who to chase: our own hero, or in a hosted world the nearest living hero out in the overworld
        _heroT -= dt; if (_heroT <= 0 || _hero == null || !IsInstanceValid(_hero)) { _heroT = .3f; _hero = PickHero(); }
        var pl = _hero;
        if (pl is Player { Veiled: true } && !Def.Boss) pl = null;   // Mireveil Wings: in flight our hero is hidden from ordinary monsters (PlayerRaidPerks.cs)
        float distP = pl == null ? 999f : (pl.GlobalPosition - GlobalPosition).Length();
        // far monsters are not drawn or run (small wildlife even sooner); Scarletta's chamber is a kilometre wide, so she never sleeps for distance
        // active cap (zones.json rules.maxActive): beyond the nearest N idle overworld monsters the rest sleep too; fighting ones always run
        bool capped = Overworld && !Def.Boss && !Ambusher && !Dead && Zones.Culled(distP) && (_state is State.Idle or State.Sleep);
        if ((capped || distP > (Def.Look != "" ? 100f : 150f)) && !Arena && !Dead && !Scarletta && !IsRaid)
        {   // asleep: hidden, and its drawn body (animation player, skeleton, character model) stops processing too (it was the bulk of the frame)
            if (!_asleep) { _asleep = true; Visible = false; if (_mdlAp != null) _mdlAp.Active = false; BodyRun(false); }
            _sleepT = PerfCfg.F("enemies.sleepCheck", .3f) * (.75f + GD.Randf() * .5f); _sleepDist = distP; _sleepBin = Overworld && !Def.Boss && !Ambusher;
            return;
        }
        if (_asleep || (!Visible && Active)) { _asleep = false; Visible = true; if (_mdlAp != null) _mdlAp.Active = true; BodyRun(true); }
        PlateTick(dt, distP);
        ShadowLod(dt);
        // level of detail (data/perf.json enemies): an idle monster far off or out of the camera's view thinks and moves every lodEvery-th
        // tick with the summed time (its move scaled to match), and one out of view does not animate; fights, puppets and near ones run every tick
        float lodK = 1f;
        bool idleFar = !NoLod && !Puppet && !Hunting && (_state is State.Idle or State.Sleep) && distP > PerfCfg.F("enemies.lodNear", 12f) && _launch <= 0 && _flash <= 0;
        bool offView = idleFar && OffView();
        if (_state != State.Dead) BodyRun(!(offView && PerfCfg.On("enemies.offViewStill")));   // (the dead: the dissolve below decides)
        if (idleFar && (offView || distP > PerfCfg.F("enemies.lodDist", 30f)) && PerfCfg.F("enemies.lodEvery", 3f) > 1)
        {
            _lodAcc += dt; if (++_lodN < (int)PerfCfg.F("enemies.lodEvery", 3f)) return;
            lodK = _lodAcc / Mathf.Max(1e-4f, dt); dt = _lodAcc; _lodN = 0; _lodAcc = 0;
        }
        else if (_lodAcc > 0) { dt += _lodAcc; _lodAcc = 0; _lodN = 0; }

        var v = Velocity;
        if (!IsOnFloor()) v.Y -= _gravity * dt; else v.Y = 0;
        if (Overworld && !Flier && !Puppet && SkyMode == "") { if (!IsOnFloor()) GroundGuard(ref v); GroundRescueTick(dt); }   // no floor built under it yet, fell through, or standing far under the land (EnemyNav.cs)
        if (_launch > 0) { v.Y = _launch; _launch = 0; }   // knock-up

        if (_recoilT > 0 || _body.Position != Vector3.Zero || _stepE.Off != 0)
        {
            _recoilT = Mathf.Max(0, _recoilT - dt); float f = _recoilT / Mathf.Max(0.01f, Feel.RecoilTime); f *= f; // snap out, ease back
            float k = f * _recoilK; _body.Position = _recoilDir * Feel.RecoilPush * k + Vector3.Down * _stepE.Tick(dt);   // (and the eased block step, BlockStep)
            _body.Scale = new Vector3(1 + Feel.RecoilSquash * k * 0.5f, 1 - Feel.RecoilSquash * k, 1 + Feel.RecoilSquash * k * 0.5f);
        }
        if (_state != State.Dead) FlinchTick(dt); else TumbleStop();
        KnockdownTick(dt);   // face down after a backstab (EnemyBackstab.cs)
        if (_killT > 0) { _killT -= dt; if (_killT <= 0) KillFlash(false); }
        // the hit flash, the wind-up's red and a status tint: written only when they change (writing every material of every monster
        // each tick made the renderer rebuild those materials all the time: the bench's fight spent most of its frame on monsters)
        // (shared materials, MatCache: the colour's material is swapped in; the wind-up red goes in eighths, so a look has few shades)
        if (_flash > 0) { _flash -= dt; if (_tk.f != 1) { _tk = (1, 0, default); Paint(true, 0, default); } }
        else
        {
            var st = Status.Tint; float w = _state == State.Wind ? 1f - Mathf.Clamp(_timer / Mathf.Max(0.01f, WindTotal), 0, 1) : 0f;
            w = Mathf.Round(w * 8f) / 8f;
            if (_tk != (0, w, st)) { _tk = (0, w, st); Paint(false, w, st); }
        }

        if (_state == State.Dead)
        {
            _deadT += dt;
            if (!Flier && _av == null)   // (a character model falls with its own death clip)
            {
                // weighted fall away from the killing blow: ease-in tip to ~80 deg over .35 s, small bounce on landing, dust for big bodies
                float fp = Mathf.Clamp(_deadT / .35f, 0, 1), ang = Mathf.DegToRad(80f) * fp * fp, bt = _deadT - .35f;
                if (bt > 0 && bt < .2f) ang -= Mathf.DegToRad(6f) * Mathf.Sin(Mathf.Pi * bt / .2f);
                _body.Quaternion = new Quaternion(_fallAxis, ang);
                if (!_dustDone && _deadT >= .35f) { _dustDone = true; if (HeightM() >= 2f || Def.Boss) Fx.Dust(GlobalPosition, Mathf.Clamp(HeightM() * .6f, 1f, 4f)); }
            }
            else if (_av == null && _mdlAp == null) _body.Rotation = new Vector3(Mathf.Lerp(0, Mathf.Pi / 2, Mathf.Clamp(_deadT / 0.5f, 0, 1)), 0, 0);
            AnimateAvatar();
            // dissolve: after the fall the body releases motes of light, then sinks, shrinks and fades away
            const float D0 = 1.4f, D1 = 2.8f;
            if (_deadT - dt < D0 && _deadT >= D0 && Visible)
            {
                var sc = Def.Realm == 1 || Def.Kind == "wraith" ? new Color(.75f, .45f, 1f) : Def.Look != "" ? new Color(1f, .95f, .8f) : new Color(1f, .7f, .35f);
                var g = new Gradient(); g.SetColor(0, new Color(1, 1, 1, .9f)); g.SetColor(1, new Color(sc, 0)); g.AddPoint(.3f, new Color(sc, .8f));
                Vfx.Sparks(GlobalPosition + Vector3.Up * HeightM() * .3f, g, Def.Boss ? 60 : 22, 1.6f, 1.4f, .2f, 2.2f, true, 35f, Vector3.Up, HeightM() * .45f);
            }
            if (_deadT >= D0)
            {
                float k = Mathf.Clamp((_deadT - D0) / (D1 - D0), 0, 1);
                _body.Position = new Vector3(0, -k * HeightM() * .5f, 0); _body.Scale = Vector3.One * (1 - k * .35f);
                Fade(k);   // each mesh's own Transparency: the shared materials are not touched
                if (k >= 1 && RespawnTime <= 0) { PoolBody(); QueueFree(); return; }   // its body is kept for the next of its kind (EnemyPool.cs)
                if (k >= 1) { Visible = false; BodyRun(false); }   // gone until it respawns: its body stops animating too (perf)
            }
            if (_deadT > 8f)
            {
                if (Puppet) Visible = false;   // the host decides when it comes back
                else if (RespawnTime > 0) { Visible = false; if (_deadT > RespawnTime && (PackId > 0 ? pl == null || (pl.GlobalPosition - _home).Length() > Zones.RespawnClear : distP > 95f) && (Def.Boss || SpawnRules.Clear(_home))) Respawn(); }   // never beside a hero or in view (SpawnRules.cs)   // packs: once no hero is near the camp
                else { PoolBody(); QueueFree(); }
            }
            Velocity = new Vector3(0, v.Y, 0); MoveAndSlide();
            return;
        }
        if (Puppet) { PuppetMove(dt); if (Scarletta) ScarPuppetTick(dt); if (IsRaid && !Dead) RaidPuppetTick(dt); _netAge += dt; if (StalePuppet) { Visible = false; CollisionLayer = 0; } else if (!Dead) CollisionLayer = 2; return; }
        AggroTick(dt);   // damage and taunt locks (EnemyAggro.cs)
        PoiseTick(dt); if (_ripT > 0) _ripT -= dt;   // poise refills after a pause; the riposte opening closes (EnemyStrike.cs)
        if (_evadeT > 0) _evadeT -= dt;
        if (IsShade) ShadeTick(dt);

        // damage over time / slow
        // statuses: damage over time (mitigated by resistances only), freeze/stun, slows and roots
        // (the callback is made once per monster: a lambda here allocated a closure for every monster on every tick)
        _dotDied = false;
        using (Prof.Scope(Prof.EnemyStatus))
        Status.Tick(dt, _dotCb ??= (type, amount, col) =>
        {
            if (_dotDied) return;
            if (Scarletta && type == "poison") { int hn = Mathf.Max(1, Mathf.RoundToInt(amount)); Hp = Mathf.Min(MaxHp, Hp + hn); FloatText.Spawn(this, GlobalPosition + new Vector3(GD.Randf() - .5f, HeightM() + 0.1f, 0), "+" + hn, new Color(.5f, 1f, .4f), 0.7f); return; }   // rot feeds her
            float d = type == "true" ? amount : amount * (1 - Mathf.Clamp(ResPct(type), -100, 90) / 100f) * Status.TakenMul;
            int n = Mathf.Max(1, Mathf.RoundToInt(d)); Hp -= n; DamageTaken += n; FloatText.Spawn(this, GlobalPosition + new Vector3(GD.Randf() - .5f, HeightM() + 0.1f, 0), n.ToString(), col, 0.7f);
            if (Hp <= 0) { _dotDied = true; Die(null); }
        });
        if (_dotDied) return;
        if (Duelist) { DuelTick(dt, pl, v); return; }   // the Shadow Duel boss has its own brain (EnemyDuelist.cs)
        if (Scarletta) { ScarTick(dt, v); return; }    // so does Scarletta (EnemyScarletta.cs)
        if (IsRaid) { RaidTick(dt, v); return; }       // and the raid bosses of data/raids.json (EnemyRaid.cs)
        if (SkyMode != "") { SkyTick(dt); return; }   // 2026-12-06: wandering fliers, cave bats and sky drakes (EnemyFlyer.cs, SkyLife.cs)
        if (Def.Fly && _cm != null) { FlyTick(dt); return; }   // birds and bats circle, flee and swoop (EnemyCreature.cs)
        if (Status.Stunned && !Def.Boss && _state != State.Sleep) { _stun = Mathf.Max(_stun, .1f); _state = State.Stagger; }
        float spdMul = Def.Boss ? Mathf.Max(.6f, Status.SpeedMul) : Status.SpeedMul;

        Vector3 move = Vector3.Zero, toP = Vector3.Zero; float dist = 999f; bool plOk = pl is IDamageable pd && !pd.Dead;
        if (plOk) { toP = pl!.GlobalPosition - GlobalPosition; toP.Y = 0; dist = toP.Length(); }
        float yawToP = plOk ? Util.YawTo(toP.X, toP.Z) : _yaw;
        bool ranged = Def.Ranged != null;
        float range = Def.Range > 0 ? Def.Range : 20f, keep = Def.Keep > 0 ? Def.Keep : 10f;
        KitTick(dt);   // attack cooldowns, boss phases (EnemyKit.cs)
        if (_teleOn && _state is not (State.Wind or State.Strike)) ClearTele();   // (a stagger or a stun broke the wind-up)
        if (_state is not (State.Wind or State.Strike or State.Recover)) _ka = null;

        switch (_state)
        {
            case State.Sleep:
                if (dist < 30f) Wake();
                break;
            case State.Idle:
                // notice a hero only when close enough and (indoors) in plain sight; then the pack nearby joins in.
                // Shades in the lair need no line of sight: they sense the living from far off and come together
                if (plOk && !Def.Neutral && !Tame && dist < AggroR && (IsShade ? ShadeMayWake() : Notices(pl!, dist, dt))) { Wake(); Alert(); break; }   // (neutral animals only answer a blow; shades: at most a few hunt at once, A-23)
                {
                    // wander: amble to a spot near home, pause, pick another (wildlife grazes slower and closer)
                    bool wild = Def.Look != "";
                    _grazeT -= dt;
                    if (_grazeT <= 0) { _grazeT = (float)GD.RandRange(3.0, 8.0); _grazeTo = NavGrazeSpot(wild ? 2f : 1.5f, wild ? 8f : FromDungeon ? 5f : 9f); }   // only a spot it can walk to and stand on (EnemyNav.cs)
                    var g = _grazeTo - GlobalPosition; g.Y = 0;
                    if (g.Length() > 0.6f && _grazeT < 4.5f) { move = g.Normalized() * Def.Spd * (wild ? 0.18f : 0.28f); _yaw = Mathf.LerpAngle(_yaw, Util.YawTo(g.X, g.Z), 1f - Mathf.Exp(-4f * dt)); }
                    if (_lead != null) LeadStep(ref move, dt);   // livestock led by a hero (EnemyCreature.cs)
                }
                break;
            case State.Flee:
            {
                if (!plOk || dist > Def.Aggro * 2.4f) { _state = State.Return; break; }
                var away = -toP; if ((GlobalPosition - _home).Length() > 70f) away = away.Normalized() + (_home - GlobalPosition).Normalized() * 0.8f; // do not run off forever
                away.Y = 0; if (away.LengthSquared() < 0.01f) away = Vector3.Forward;
                _yaw = Mathf.LerpAngle(_yaw, Util.YawTo(away.X, away.Z), 1f - Mathf.Exp(-9f * dt));
                move = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw)) * Def.Spd;
                break;
            }
            case State.Chase:
                // overworld leash (zones.json rules): too far from the camp, or the hero got well away -> give up, evade and run home
                if (OwLeash && plOk && ((GlobalPosition - _home).Length() > Zones.Leash || dist > Mathf.Max(AggroR * Zones.LeashHeroMul, Zones.LeashHeroMin))) { GiveUp(); break; }
                if (plOk && GiveUpTick(dt, pl, dist)) break;   // chased a while without landing or taking a blow (or out of sight): give up (EnemyAi.cs)
                if (!plOk || (!OwLeash && !NoLeash && !Arena && !Summoned && !FromDungeon && (dist > Def.Aggro * 2.5f || (GlobalPosition - _home).Length() > 90f))) { _state = State.Return; break; }
                // dungeon monsters give up when you get well away (or they are dragged too far from their room), and go back to wandering
                // (2026-12-05 leash: a real give-up, evading and calm for a moment, so it truly walks back instead of turning round at once; tuning.json game.leash)
                if (FromDungeon && !Def.Boss && !Summoned && DungeonLeashed(dist)) { GiveUp(); break; }
                if (Def.Boss && CurrentBoss != this) CurrentBoss = this;
                _yaw = Mathf.LerpAngle(_yaw, yawToP, 1f - Mathf.Exp(-10f * dt));
                _timer -= dt;
                if (Def.Summon != null) { _summonT -= dt; if (_summonT <= 0 && _summoned < 4) { _summonT = 14f; SummonAdds(); } }
                if (Def.Breath) { _breathCd -= dt; if (_breathCd <= 0 && dist < 24f) { _state = State.Breath; _breathT = 0; _breathCd = 9f; Sfx.Play("roar"); break; } }
                if (ranged)
                {
                    // in a dungeon a shooter with a wall between it and the hero (the next room, round a doorway) walks the grid way until it
                    // sees them, instead of standing in range shooting the wall (wraiths stood still 11 m off, round-10 autoplay)
                    bool blind = FromDungeon && plOk && dist > 3f && !ChaseSees(pl!);
                    if (dist > range * 0.9f || blind) move = ChaseDir(toP, pl) * Def.Spd;   // (round walls in a dungeon, EnemyAi.cs)
                    else if (dist < keep) move = -toP.Normalized() * Def.Spd * 0.8f;
                    else move = RangedStrafe(toP, dt) * Def.Spd * 0.4f;   // circles the hero; turns the other way when a wall stops it (EnemyAi.cs)
                    // its kit (EnemyKit.cs): volleys, a ground blast at the hero, a kick when the hero is close; out of sight only what needs no sight
                    if (_timer <= 0 && plOk && (!blind || dist <= 3f) && KitTry(pl!, dist, CanReachUp(pl))) break;
                }
                else
                {
                    // A-04: a target standing on a ledge above (or in a pit below) is out of reach unless this monster is tall enough
                    // (Combat.cs Melee.Reaches): no swinging at the air, it keeps closing in to the foot of the ledge and waits there
                    if (CrowdWait(pl, dist, toP, dt, ref move)) break;   // too many on this hero already: hold the ring and circle (EnemyCrowd.cs)
                    bool vReach = CanReachUp(pl);
                    if (dist > Def.Reach * 0.8f || (!vReach && dist > Def.R * _scale + Tune.F("melee.crowdGap", .7f))) move = ChaseDir(toP, pl) * Def.Spd;   // (layered dungeon floors: by the stairs, EnemyAi.cs)
                    // its kit (EnemyKit.cs): the attack that fits the distance and is off cooldown (a gap-closer from further off, the blow up
                    // close). A-04 stays the gate for blows on the ground: no wind-up at a foe it cannot reach
                    if (_timer <= 0 && plOk && !KitTry(pl!, dist, vReach) && vReach && dist > Def.R * _scale + Tune.F("melee.crowdGap", .7f) + .3f)
                        move = ChaseDir(toP, pl) * Def.Spd * .6f;   // ready but nothing fits from here (its blows reach shorter than its stopping distance): step in
                }
                break;
            case State.Wind:
            {
                if (!KitCommitted) _yaw = Mathf.LerpAngle(_yaw, yawToP, 1f - Mathf.Exp(-12f * dt));   // (a locked ground shape: committed, no more turning)
                _timer -= dt;
                if (KitWindTick(pl)) break;   // the shape follows, then locks; a feint stops here (EnemyKit.cs)
                bool shot = KaShot, area = _ka != null && _ka.IsArea;
                // a blow: lunge in over the last third of the wind-up so it lands in contact, not from a step away
                if (!shot && !area && _timer < KaWind * .35f && dist - Def.R * _scale > .9f)
                    move = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw)) * Mathf.Min(Def.Spd * 2.2f, (dist - Def.R * _scale - .7f) / Mathf.Max(.05f, _timer));
                if (_timer <= 0)
                {
                    if (plOk)
                    {
                        if (shot) KitShoot(pl!);   // (a shot at a pet lands on it directly)
                        else if (area) { KitStrikeBegin(pl); break; }   // a ground shape goes live (EnemyKit.cs)
                        else
                        {   // a blow: a live hitbox for a moment (weapon blade, jaws or a strike sphere: EnemyStrike.cs)
                            { var ef = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw)); BlockFx.Enemy(GlobalPosition + Vector3.Up + ef * Def.Reach * .7f, 0f, Damage, Def.Boss); }
                            BeginStrike(); break;
                        }
                    }
                    if (Dead) break;   // a shot reflected back killed it
                    ClearTele(); KitAfter();   // the combo's next attack, else recover
                }
                break;
            }
            case State.Strike:
                if (_ka != null && _ka.IsArea)
                {   // a ground shape: committed to it; a charge runs its line, a leap flies to its circle (EnemyKit.cs)
                    _timer -= dt; KitStrikeTick(pl, ref move, ref v, dt);
                    if (Dead) break;
                    if (_timer <= 0) KitAfter();
                    break;
                }
                _yaw = Mathf.LerpAngle(_yaw, yawToP, 1f - Mathf.Exp(-Tune.F("enemyAtk.strikeTurn", 2f) * dt));   // committed: it only partly tracks a dodge
                if (!ranged) StrikeLunge(ref move, dist);   // a short step in on the blow (EnemyNav.cs)
                _timer -= dt; StrikeTick(pl);
                if (Dead) break;   // killed by its own blow (thorns, a reflect): Recover would raise it again at <= 0 hp (autoplay: a slime at -6/200)
                if (_timer <= 0) KitAfter();   // a combo goes on, else recover
                break;
            case State.Recover:
                _timer = Mathf.Min(_timer, Mathf.Max(1.2f, Def.Cd * .6f * _phCd)) - dt;   // (capped: no path may leave it standing here)
                if (_timer <= 0) { _state = State.Chase; _timer = KitNextGap(); }   // now and then a longer hesitation (kit pause)
                break;
            case State.Stagger:
                _stun -= dt; if (_stun <= 0) { _state = Def.Flee ? State.Flee : State.Chase; _timer = 0.3f; }
                break;
            case State.Return:
            {
                var back = _home - GlobalPosition; back.Y = 0;
                // 2026-12-05 the owner: no health back for running away. Only bosses keep their reset (EnemyAi.cs LeashHeals); others keep their wounds
                if (back.Length() < 2f) { _state = Def.Kind == "dragon" ? State.Sleep : State.Idle; if (LeashHeals) Hp = MaxHp; break; }
                if (LeashHeals) Hp = Mathf.Min(MaxHp, Hp + MaxHp * 0.1f * dt);
                if (FromDungeon) ReturnWay(ref back);   // round the walls, back to its room (DungeonShape.cs WayTo)
                _yaw = Mathf.LerpAngle(_yaw, Util.YawTo(back.X, back.Z), 1f - Mathf.Exp(-8f * dt));
                move = back.Normalized() * Def.Spd * 1.2f;
                if (plOk && _evadeT <= 0 && !Calmed && dist < AggroR * 0.6f) _state = Def.Flee ? State.Flee : State.Chase;
                break;
            }
            case State.Breath:
            {
                _yaw = Mathf.LerpAngle(_yaw, yawToP, 1f - Mathf.Exp(-3f * dt));
                _breathT += dt;
                if (_breathT < 1.0f) { if (!_noEmit) { _noEmit = true; _tk = (-1, 0, default); } break; }   // (glow out: the slots take an unlit variant)
                if (_breathT < 2.8f)
                {
                    _tick += dt;
                    var fwd = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw));
                    var mouth = GlobalPosition + fwd * 4f + Vector3.Up * 4.4f;
                    for (int i = 0; i < 2; i++) Fx.Burst(mouth + fwd * (float)GD.RandRange(0, 14), new Color(1f, 0.5f + GD.Randf() * 0.3f, 0.1f), 2, 3f, 0.5f, 0.35f, 1f, "fire");
                    if (_tick >= 0.25f)
                    {
                        _tick = 0;
                        if (plOk && dist < 22f && Mathf.Abs(Util.AngDiff(_yaw, yawToP)) < 0.55f)
                            ((IDamageable)pl!).TakeHit(OnHit(new HitInfo { Damage = Damage * 0.35f, From = GlobalPosition, Knock = 1f, NoBlock = true, IsProjectile = true, Attacker = this }));
                    }
                    break;
                }
                _state = State.Recover; _timer = 1.2f;
                break;
            }
        }

        _kb = _kb.MoveToward(Vector3.Zero, 22f * dt);
        // the block world: monsters wade slowly through water and lava and float rather than sink like stones
        if (BlockWorld.Enabled && BlockWorld.FluidAt(GlobalPosition + Vector3.Up * .6f) != "") { spdMul *= Blocks.F("fluids.swim.enemySpeed", .55f); v.Y = Mathf.Max(v.Y, -1.5f); }
        var _mv = Prof.Scope(Prof.EnemyMove);   // (profiler part: steering, block steps, MoveAndSlide; ends after the contact step below)
        bool navJump = NavSteer(ref move, dt); NavGrazeStuck();   // round walls and out of corners on the blocks (EnemyNav.cs)
        if (Detouring && move.LengthSquared() > .01f) _yaw = Mathf.LerpAngle(_yaw, Util.YawTo(move.X, move.Z), 1f - Mathf.Exp(-12f * dt));   // going round: face the way it walks
        CrowdPush(plOk ? pl : null, dist, ref move, ref v);   // apart from the pack, off backs, out of heroes (EnemyCrowd.cs)
        MoveWant = move * spdMul;
        v.X = move.X * spdMul + _kb.X; v.Z = move.Z * spdMul + _kb.Z;
        if (navJump && IsOnFloor() && _state != State.Idle) v.Y = Tune.F("enemyNav.jump", 6.8f);
        // ledges up to a whole block: monsters walk up them like stairs (the drawn body eases up) and follow a drop down without falling
        FloorSnapLength = BlockStep.DownMax;
        if (BlockWorld.Enabled && BlockStep.StepUp(this, v, .42f, Mathf.Clamp(HeightM() * .9f, .8f, 1.75f)) is var stepUpM && stepUpM > 0) { _stepE.Add(stepUpM); _body.Position += Vector3.Down * stepUpM; }
        float stepY0 = GlobalPosition.Y; bool stepFloor0 = IsOnFloor();
        Velocity = v * lodK;   // (level of detail: one move standing for lodK ticks)
        MoveAndSlide();
        if (lodK != 1f) Velocity /= lodK;
        if (stepFloor0 && IsOnFloor() && stepY0 - GlobalPosition.Y is var stepDrop && stepDrop > .2f && stepDrop <= BlockStep.DownMax + .05f) { _stepE.Add(-stepDrop); _body.Position += Vector3.Up * stepDrop; }
        else if (BlockWorld.Enabled && !Flier) BlockStep.StickDown(this, stepFloor0);   // rolled off a block edge: down like a stair
        if (NavContactStep() is var navUp && navUp > 0) { _stepE.Add(navUp); _body.Position += Vector3.Down * navUp; }   // pressed into a step it can climb (EnemyNav.cs)
        _mv.Dispose();
        Rotation = new Vector3(0, _yaw, 0);
        if (_legs.Count > 0)
        {
            // gait: diagonal pairs swing together, stride speed follows ground speed
            float hs = new Vector2(Velocity.X, Velocity.Z).Length(), amt = Mathf.Clamp(hs / Mathf.Max(1f, Def.Spd * 0.6f), 0, 1);
            _legPh = Mathf.Wrap(_legPh + hs * dt * 2.2f / Mathf.Max(0.25f, Def.R), 0, Mathf.Tau);
            for (int i = 0; i < _legs.Count; i++) { float ph = _legPh + ((i == 0 || i == 3) ? 0 : Mathf.Pi); _legs[i].Rotation = new Vector3(Mathf.Sin(ph) * 0.65f * amt, 0, 0); }
        }
        using (Prof.Scope(Prof.EnemyAnim)) AnimateAvatar();
    }

    // ------------------------------------------------------------------ pets (Pet.cs): this enemy as a body only, and being bound in a Soul Cube (Cube.cs)
    /// <summary>Only the model: no AI, collision, group or nameplate. The owner (Pet, the pets menu, a ridden pet) moves it and sets PetVel.</summary>
    public bool PetBody; public Vector3 PetVel;
    /// <summary>A pet that drew this monster's anger (it hit it): fought instead of the hero for a few seconds.</summary>
    public Node3D? PetFoe; float _petAggroT; bool _enraged;
    public bool CatchBusy;   // inside a cube right now (Cube.cs)
    void PetBodyTick(float dt)
    {
        Velocity = PetVel;
        if (_flash > 0) { _flash -= dt; if (_tk.f != 1) { _tk = (1, 0, default); Paint(true, 0, default); } if (_flash <= 0) { _tk = (0, 0, default); Paint(false, 0, default); } }
        if (_state == State.Wind) { _timer -= dt; if (_timer <= 0) { _state = State.Recover; _timer = .3f; } }
        else if (_state == State.Recover) { _timer -= dt; if (_timer <= 0) _state = State.Idle; }
        else if (_state == State.Stagger) { _stun -= dt; if (_stun <= 0) _state = State.Idle; }
        if (_state != State.Dead) FlinchTick(dt);
        else { _deadT += dt; if (_mdlAp == null && _av == null) _body.Quaternion = new Quaternion(Vector3.Forward, Mathf.DegToRad(80f) * Mathf.Clamp(_deadT / .35f, 0, 1)); }
        if (_legs.Count > 0)
        {
            float hs = new Vector2(PetVel.X, PetVel.Z).Length(), amt = Mathf.Clamp(hs / Mathf.Max(1f, Def.Spd * 0.6f), 0, 1);
            _legPh = Mathf.Wrap(_legPh + hs * dt * 2.2f / Mathf.Max(0.25f, Def.R), 0, Mathf.Tau);
            for (int i = 0; i < _legs.Count; i++) { float ph = _legPh + ((i == 0 || i == 3) ? 0 : Mathf.Pi); _legs[i].Rotation = new Vector3(Mathf.Sin(ph) * 0.65f * amt, 0, 0); }
        }
        AnimateAvatar();
    }
    /// <summary>Pet body: play the attack (stretched to the wind-up).</summary>
    public void PetSwing(float wind) { if (_state == State.Dead) return; _state = State.Wind; _timer = Mathf.Max(.15f, wind); _swingSerial++; }
    /// <summary>Pet body: flash and flinch from a blow.</summary>
    public void PetFlinch(Vector3 from)
    {
        if (_state == State.Dead) return; _flash = .12f; var away = GlobalPosition - from; away.Y = 0;
        if (away.LengthSquared() > .001f) { _recoilDir = GlobalTransform.Basis.Inverse() * away.Normalized(); Flinch(1); }
    }
    /// <summary>Pet body: knocked out (death clip) or back on its feet.</summary>
    public void PetDown(bool down) { _state = down ? State.Dead : State.Idle; _deadT = 0; if (!down) { _body.Rotation = Vector3.Zero; _body.Position = Vector3.Zero; } }
    /// <summary>Bound in a cube: gone without loot or experience (quests, arena waves and dungeon bosses still count it), respawning like a kill.</summary>
    public void Captured()
    {
        if (Dead) return;
        if (Puppet)
        {   // a friend's copy: the host runs it, so the binding lands there as a killing blow (the host's rules pay it out)
            PuppetHit(new HitInfo { Damage = MaxHp * 50 + 9999, Type = "true", From = GlobalPosition, IsPlayer = true, NoText = true, Attacker = Player.Instance });
        }
        ClearTele(); _state = State.Dead; _deadT = 3f; CollisionLayer = 0; CollisionMask = 1; _label.Visible = false; if (_aura != null) _aura.Visible = false; _body.Visible = false; Hp = 0; Status.Clear();
        if (CurrentBoss == this) CurrentBoss = null;
        if (Puppet) { RespawnTime = 1e9f; return; }
        if (Arena) Arenas.OnEnemyDown(this); else Quests.OnKill(Type, Def.Realm, Def.Boss);
        if (Def.Boss) { Ui.Banner(Def.N, "is bound"); if (FromDungeon) Dungeon.OnBossDown(this); }
        if (FromDungeon && NetIdx >= 0) RespawnTime = 1e9f;   // keep the (hidden) body so its index stays valid for friends
        else if (PackId > 0 && Overworld && !Def.Boss && !Ambusher) RespawnTime = Zones.RespawnRoll() * Threat.RespawnMul;
        else if (!Arena && !Summoned && !FromDungeon && !Ambusher && RespawnTime <= 0) RespawnTime = (Def.Boss ? Tune.F("monsters.bossRespawn", 600) : Tune.F("monsters.respawn", 260)) * Threat.RespawnMul;
    }
    /// <summary>Broke out of a cube: wakes up angry and hits harder (once).</summary>
    public void Enrage()
    {
        if (Dead || Calm) return; Wake(); if (_state == State.Idle || _state == State.Sleep) _state = State.Chase;
        if (!_enraged) { _enraged = true; Damage *= PetDb.R("enrageDamage", 1.2f); }
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, HeightM() + .6f, 0), "Enraged!", new Color(1f, .4f, .3f), .9f);
    }

    // ------------------------------------------------------------------ character model (humanoid foes listed in data/avatar.json "enemies")
    Avatar? _av;
    void BuildAvatar(System.Text.Json.JsonElement fc, float s)
    {
        float k = JsonUtil.F(fc, "scale", 1f);
        var ap = new Appearance { Female = Avatar.Str(fc, "body") == "female", Skin = Avatar.Str(fc, "skin") != "" ? Color.FromHtml(Avatar.Str(fc, "skin")) : new Color(.86f, .66f, .5f), Hair = new Color(.18f, .12f, .08f) };
        if (Realm_() == 1) ap.Skin = ap.Skin.Lerp(new Color(.55f, .45f, .7f), .5f);   // Shadow-realm foes are tinted like the realm
        // s = the type's size from enemies.json, k = an extra factor from avatar.json
        // KayKit model by type (data/avatar.json kaykit.enemies); Shadow-realm foes get the realm's violet over it
        if (Def.Size > 0) k *= Def.Size;   // enemies.json "size" (World Lab pick & edit) also sizes a character-model foe
        _av = new Avatar { Name = "Avatar", Scale = Vector3.One * k * s, KayRole = "foe:" + Type, KayTint = Realm_() == 1 ? new Color(.8f, .72f, .95f) : null }; _body.AddChild(_av); _av.Build(ap, Type + GetInstanceId());
        var tint = Avatar.Str(fc, "tint") != "" ? Color.FromHtml(Avatar.Str(fc, "tint")) : (Color?)null;
        string wt = Avatar.Str(fc, "weapon", "sword");
        _av.Dress(Avatar.Outfit(fc), wt, tint ?? Colors.White, tint);
    }
    /// <summary>Clip from the AI state: wind-up plays the attack (stretched to the wind-up), stagger a hit, death the death clip.</summary>
    void AnimateAvatar()
    {
        AnimateModel();
        if (_av == null) return;
        if (KdPose()) return;   // lying face down after a backstab (EnemyBackstab.cs)
        float hs = new Vector2(Velocity.X, Velocity.Z).Length();
        switch (_state)
        {
            case State.Dead: _av.Play("die", _deathBlend, _av.ClipLength(Avatar.Clip("die")) / Mathf.Max(.1f, _deathRate)); return;
            case State.Wind:
            case State.Strike:
                if (KaShot && (_ka == null || _ka.Anim == "") && Def.Ranged != null) { _av.Play("shoot", Avatar.Blend("toAttack", .1f), Mathf.Max(.3f, WindTotal / .6f), _av.Cur == "" || !_av.Busy && _windStart, _swing); _windStart = false; return; }
                {   // the same sword clips as the hero, its own timing: wind-up, a held top (the telegraph), the strike as the hitbox goes live;
                    // the kit attack's own animation (a chop, a thrust, a sweep, an overhand throw: EnemyKit.cs), else the weapon's list
                    bool fresh = _avSerial != _swingSerial; _avSerial = _swingSerial; if (fresh) _swing++;
                    if (_av.PlayAttack(KaAvatarAnim(), WindTotal + Tune.F("enemyAtk.lead", .06f), fresh, -1, KaShot ? 0f : KaPause)) return;
                    _av.Play(Def.Slam ? "powerHeavy" : "melee", .1f, Mathf.Max(.3f, WindTotal / .6f), fresh, _swing); return;
                }
            case State.Stagger: { bool fresh = _avHit != _hitSerial; _avHit = _hitSerial; _av.Play(_av.HasClip(_hitKind) ? _hitKind : "hit", Avatar.Blend("toHit", .06f), 0, fresh); return; }
            case State.Recover when !_av.AttackDone: return;   // the follow-through plays out
            case State.Recover when _av.Cur.StartsWith("atk_") && !_av.Cur.StartsWith("atk_rec") && Def.Ranged == null: _av.PlayRecovery(Def.Slam ? "recHook" : "recA", Mathf.Max(.3f, _timer)); return;
        }
        if (_state != State.Recover) { _windStart = true; if (_state == State.Chase && _av.Busy) return; }
        if (_av.Busy) return;
        _av.Move(hs, true, true, false);
        if (_state == State.Recover) _swing++;
    }
    bool _windStart = true; int _swing;

    // ------------------------------------------------------------------ multiplayer
    Node3D? PickHero()
    {
        var me = Player.Instance;
        if (_petAggroT > 0 && PetFoe is Pet pf && IsInstanceValid(pf) && !pf.Dead && pf.Visible) return pf;   // a pet bit it: it turns on the pet for a while
        if (!Net.Active || Puppet || Arena || (Ambusher && NetIdx < 0) || (FromDungeon && !Dungeon.Shared)) return me;   // shared ambushers hunt any hero
        if (AggroHero is { } locked) return locked;   // drawn by damage or a taunt (EnemyAggro.cs)
        Node3D? best = null; float bd = float.MaxValue;
        foreach (var h in FromDungeon ? Net.DungeonHeroes() : Net.WorldHeroes()) { float d = h.GlobalPosition.DistanceSquaredTo(GlobalPosition); if (d < bd) { bd = d; best = h; } }
        return best ?? (Net.Dedicated ? null : me);   // the online server's own (hidden) hero is never chased
    }

    public const int NetStride = 11;   // index + x, y, z, yaw, hp, state, wind-up progress, max hp, level, statuses (bits)
    /// <summary>Enemies per snapshot packet: keeps each packet under one network frame (~1100 of ~1400 bytes); bigger unreliable packets broke the connection.</summary>
    public const int NetPerPacket = 1100 / (4 * NetStride);
    /// <summary>Host: this enemy's state for a snapshot.</summary>
    public void NetWrite(List<float> b)
    {
        if (Scarletta && !Dead) { ScarWrite(b); return; }
        if (IsRaid && !Dead) { RaidWrite(b); return; }   // the raid boss's move, bars and move serial (EnemyRaid.cs)   // her move, health bars and the Bloom ride in the state slots
        var p = GlobalPosition; b.Add(p.X); b.Add(p.Y); b.Add(p.Z); b.Add(_yaw); b.Add(Hp); b.Add((float)_state);
        b.Add(_state == State.Wind ? Mathf.Clamp(_timer / Mathf.Max(.01f, WindTotal), 0, 1) : 1f);
        b.Add(MaxHp); b.Add(Level);   // scaling depends on the host's hero and the lobby, so friends take the host's numbers
        b.Add(Dmg.Mask(Status));      // statuses live on the host's copy: friends see the icons (and the tint) too
    }
    /// <summary>Client: apply a snapshot from the host.</summary>
    public void NetRead(float[] f, int k)
    {
        _netAge = 0;   // the host still knows it: draw it
        if (Scarletta) { ScarRead(f, k); return; }
        if (IsRaid) { RaidRead(f, k); return; }
        _netPos = new Vector3(f[k], f[k + 1], f[k + 2]); _netYaw = f[k + 3]; Hp = f[k + 4]; var st = (State)(int)f[k + 5];
        MaxHp = Mathf.Max(1, f[k + 7]); int lv = (int)f[k + 8];
        if (lv != Level && lv > 0) { Level = lv; if (!Summoned && DefOverride == null && _label != null) _label.Text = UpgradeLine() + Def.N + $"  Lv{Level}"; }
        Dmg.FromMask(f[k + 9], Status);   // display only: puppets never tick statuses
        if (!_netHas) { _netHas = true; GlobalPosition = _netPos; _yaw = _netYaw; }
        if (st == State.Dead) { if (!Dead) PuppetDie(); return; }
        if (Dead) { Respawn(); GlobalPosition = _netPos; }
        if (st == State.Wind && _state != State.Wind) _swingSerial++;   // a new blow: the model restarts its attack
        _state = st; if (st == State.Wind) _timer = f[k + 6] * WindTotal;
        if (st == State.Breath) _breathT = 1.2f;
    }
    void PuppetDie()
    {
        _state = State.Dead; _deadT = 0; CollisionLayer = 0; _label.Visible = false; Hp = 0;
        if (CurrentBoss == this) CurrentBoss = null; RespawnTime = Ambusher ? 0 : 1e9f; if (_aura != null) _aura.Visible = false;   // ambushers never come back: free them after the fade
        Status.Clear();
        Fx.Burst(GlobalPosition + Vector3.Up, Def.Kind == "wraith" ? new Color(0.7f, 0.4f, 1f) : new Color(0.8f, 0.2f, 0.2f), 16, 5f, 0.6f, 0.12f, -6f, "magic");
        if (FromDungeon && Def.Boss) { Ui.Banner(Def.N, "has fallen"); Sfx.Play("level"); Dungeon.OnBossDown(this); }   // party dungeon: the way down opens for everyone
        if (IsShade) ShadeDrops();   // each hero rolls their own drops
    }
    /// <summary>Client puppet: glide toward the host's position and heading; legs follow the actual speed.</summary>
    void PuppetMove(float dt)
    {
        if (DuelPeer != 0)
        {
            var h = Net.I?.HeroOf(DuelPeer);
            if (h != null) { GlobalPosition = h.GlobalPosition; Hp = h.Hp; MaxHp = Mathf.Max(1, h.MaxHp); Visible = true; }
            return;
        }
        if (!_netHas) return;   // no word from the host yet (too far away): stay where the world placed us
        var before = GlobalPosition;
        var goal = BlockWorld.PuppetGround(_netPos, Flier);   // 2026-12-05: on this game's blocks where the host stood it on ground dug away here (FallingBlock.cs)
        if (before.DistanceTo(goal) > 8f) { GlobalPosition = goal; ResetPhysicsInterpolation(); } else GlobalPosition = before.Lerp(goal, 1f - Mathf.Exp(-10f * dt));
        _yaw = Mathf.LerpAngle(_yaw, _netYaw, 1f - Mathf.Exp(-10f * dt)); Rotation = new Vector3(0, _yaw, 0);
        if (_state == State.Wind) _timer = Mathf.Max(0, _timer - dt);
        // every body animates from the host's movement: models, procedural animals and (2026-12-05) character-model foes, which stood frozen
        // in their idle before; Scarletta's and the raid bosses' puppet ticks drive their own bodies from this Velocity
        Velocity = before.DistanceTo(GlobalPosition) > 7.9f ? Vector3.Zero : (GlobalPosition - before) / Mathf.Max(dt, .001f);   // (a snap is not a sprint)
        if (_av != null && !Scarletta && !IsRaid) AnimateAvatar(); else if (_mdlAp != null || _cm != null) AnimateModel();
        if (_legs.Count > 0)
        {
            float hs = new Vector2(GlobalPosition.X - before.X, GlobalPosition.Z - before.Z).Length() / Mathf.Max(dt, .001f), amt = Mathf.Clamp(hs / Mathf.Max(1f, Def.Spd * 0.6f), 0, 1);
            _legPh = Mathf.Wrap(_legPh + hs * dt * 2.2f / Mathf.Max(0.25f, Def.R), 0, Mathf.Tau);
            for (int i = 0; i < _legs.Count; i++) { float ph = _legPh + ((i == 0 || i == 3) ? 0 : Mathf.Pi); _legs[i].Rotation = new Vector3(Mathf.Sin(ph) * 0.65f * amt, 0, 0); }
        }
    }
}
