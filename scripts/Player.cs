using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;



/// <summary>The hero: movement, roll, four weapon types (sword, bow, wand, staff), block/parry, four spells, potions, interaction, horse.</summary>
public partial class Player : CharacterBody3D, IDamageable
{
    public static Player? Instance;

    public CameraRig? Rig;
    bool _sprWas; float _skidT;   // sprint start/stop feel
    // A-02: sprinting is worked out fresh every physics frame from the input (false whenever the walking code does not run: rolling, flying,
    // dead, leaping...). Out of breath (_sprTired): the bar ran empty while sprinting, so the hero jogs until it has refilled to
    // stamina.sprintResume; without it the sprint flickered on and off around 1 stamina and the bar never refilled while the key was held.
    bool _sprinting, _sprTired;
    /// <summary>The hero is sprinting this frame / is out of breath (PadInput ends its toggled run on these; Avatar picks the sprint clip).</summary>
    public bool Sprinting => _sprinting; public bool SprintTired => _sprTired;
    /// <summary>A-04: the height the hero stands at for melee reach (Combat.cs MeleeReach): the feet, but a jump does not lift it (the
    /// ground left behind counts until the hero lands or drops below it); flying and swimming use the real height.</summary>
    public float StandY { get; private set; } = float.MaxValue;
    public float Hp, Mp, St;
    public bool Dead { get; private set; }
    public bool Mounted { get; private set; }
    public string Prompt = "";
    public float ShiftFlash;
    public readonly StatusSet Statuses = new();   // statuses on the hero (enemy on-hit effects come in the next round)

    const float Accel = 40f, AirAccel = 10f;
    public static float HeroHeight => 1.8f * HeroScale;   // the capsule (_Ready): feet to head, for melee reach (A-04); x game.scale.hero
    const float JumpVelocity = 6.0f;   // the roll and the backstep: data/tuning.json game.roll / game.backstep (PlayerCombat.cs)

    SwordTrail _trail = null!;
    Node3D _model = null!, _horse = null!;
    AttackDef? _atk; float _spinBase; float _capeX, _landT; bool _wasFloor = true;
    float _walkPh, _walkAmt, _idleT;
    float _gravity, _modelYaw, _rollT, _rollCd, _stLockT, _inv, _stagger, _deadT;
    Vector3 _rollDir, _kb;
    bool _lmbPrev; float _lmbHold;
    float _atkT, _atkDur, _comboT, _blockT, _queueT, _castT, _castDur; bool _queuePower, _hasQueue;
    int _combo; bool _atkPower, _hitDone, _blocking, _fired;
    ulong _noStMsg; float _airT; FootPlant? _feet;
    float _riposteT;   // after a parry: the next hit within this many seconds is a x2 riposte
    float RiposteMul() { if (_riposteT <= 0) return 1f; _riposteT = 0; FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.3f, 0), "Riposte!", new Color(1, .85f, .4f), 1.2f); return Tune.F("guard.riposteMul", 2f); }
    Vector3 _hitKb, _walkV; int _hurtSerial, _avHurt; Enemy? _magnet;   // knockback from blows, hit-clip restarts, the foe a melee swing steps in on
    public static float RunSpeed { get { Feel.Load(); return Feel.Run; } }        // data/feel.json "move"
    public static float SprintSpeed { get { Feel.Load(); return Feel.Sprint; } }
    float _heavyT; static float HeavyGather => Tune.F("attack.heavyGather", .25f); bool _heavyFresh; string _preHeavy = "";
    int _blockHitSerial, _avBlockHit; bool _gettingUp;   // the guard knocked back by a blocked blow; the get-up after a knockdown   // heavy attack: seconds between pressing and the swing
    AttackStep? _step;   // the basic-attack chain step being swung (data/attacks.json)
    bool _pressPerfect, _stepPerfect, _allPerfect = true; float _stepTotal;   // combo rhythm: press landed in the last part of the previous step's recovery
    float _recT, _recDur, _recPending; string _recClip = "";   // weight: the pause after a swing before the next one (attacks.json "recovery")
    /// <summary>For the pose packet: which attack animation is playing (index in avatar.json attackAnims + 1, 0 = none) and when its blow lands (s).</summary>
    public int NetAtkAnim; public float NetAtkHit;
    /// <summary>For the test bots: a swing is playing / the pause after one is running.</summary>
    public bool Attacking => _atkT > 0;
    public bool Blocking => _blocking; public bool Rolling => _rollT > 0;   // read by the Shadow Duel boss
    public FootPlant? Feet => _feet;
    /// <summary>Fighting right now (the guarded stance); otherwise the hero stands relaxed.</summary>
    public bool InCombat => _combatT > 0 || _atkT > 0 || _castT > 0 || _blocking;
    float _combatT, _combatScan;
    void Fought() => _combatT = Mathf.Max(_combatT, Tune.F("player.combatStanceSeconds", 6)); public bool Recovering => _recT > 0 || (_atkT <= 0 && _recPending > 0);
    public AttackStep? CurrentStep => _step; public int ComboIndex => _combo;
    float _undyReady; string _shownType = "";
    float _regenAcc;

    public override void _Ready()
    {
        Instance = this;
        AddToGroup("player"); HitboxDebug.Register(); Shapeshift.Register();   // the /hitbox dev view (Hitbox.cs); /form and /ride (Shapeshift.cs)
        CollisionMask = 1 | 2;
        _gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity");
        Hp = Game.D.MaxHp(); Mp = Game.D.MaxMp(); St = Game.D.MaxSt();
        AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = HeroR, Height = HeroH }, Position = new Vector3(0, HeroH * .5f, 0) });   // (x game.scale.hero)
        ViewH = 1.6f * HeroScale;
        // stay on the ground over bumps and down hills (the default 0.1 m snap launched the hero off every downslope), same speed up and down
        FloorSnapLength = .6f; FloorMaxAngle = Mathf.DegToRad(50); FloorConstantSpeed = true; FloorStopOnSlope = true;
        BuildModel();
        Game.Changed += OnGearChanged;
        RefreshWeapon();
    }

    public override void _ExitTree() { Game.Changed -= OnGearChanged; if (Instance == this) Instance = null; }
    /// <summary>Alt-tab while holding a key: the release never arrives, so drop held movement and sprint.</summary>
    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut)
            foreach (var a in new[] { Inputs.Sprint, Inputs.Forward, Inputs.Back, Inputs.Left, Inputs.Right, Inputs.Attack, Inputs.Guard }) Inputs.ForceRelease(a);   // A-02: real release events (Input.ActionRelease alone leaves a held key pressed)
    }
    void OnGearChanged() { Hp = Mathf.Min(Hp, Game.D.MaxHp()); Mp = Mathf.Min(Mp, Game.D.MaxMp()); St = Mathf.Min(St, Game.D.MaxSt()); RefreshWeapon(); }

    // ------------------------------------------------------------------ model
    HeroRig _rig = null!; OmniLight3D _glow = null!;
    public HeroRig Rig3D => _rig;
    void BuildModel()
    {
        _rig = new HeroRig { Name = "Model" }; AddChild(_rig); _model = _rig;
        _rig.Build(Races.Look(Game.D));
        _rig.Scale *= HeroScale;   // 2026-12-06 (the owner: "scale player model and npcs down by 20 percent"): data/tuning.json game.scale.hero
        if (Avatar.Available)
        {
            // the drawn hero: base body + separate gear models. HeroRig stays as the invisible pose source (hand targets, look-at).
            var ap = Races.Look(Game.D); _av = new Avatar { Name = "Avatar", Scale = new Vector3(1 / ap.Bulk, 1 / ap.Height, 1 / ap.Bulk) };
            _rig.AddChild(_av); _av.Build(ap, Game.D.Name); _av.OwnHeadLayer = true; HideRig();   // head pieces on their own layer: the first-person camera skips them
            _feet = FootPlant.Attach(_av, GetRid());   // feet on slopes
            if (_feet != null) _feet.Stepped = at => { float sp = new Vector2(Velocity.X, Velocity.Z).Length(); if (sp > .6f && IsOnFloor() && !Mounted) { Sfx.Step(at, this, sp); Rig?.StepBob(); } };   // footsteps on the real footfalls   // the cape is an equipment slot now (Avatar.Dress)
        }
        _trail = new SwordTrail(); AddChild(_trail);
        // a soft light around the hero that grows in the dark (night, Shadow realm, dungeons)
        _glow = new OmniLight3D { LightColor = new Color(1f, .86f, .65f), OmniRange = 9f, LightEnergy = 0f, ShadowEnabled = false, Position = new Vector3(0, 2.3f, .3f), LightSpecular = .1f };
        AddChild(_glow);

        _horse = new Node3D { Visible = false }; AddChild(_horse);
        var hm = new StandardMaterial3D { AlbedoColor = new Color(0.4f, 0.26f, 0.16f) };
        _horse.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.7f, 0.8f, 2.0f) }, MaterialOverride = hm, Position = new Vector3(0, 1.0f, 0) });
        _horse.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.35f, 0.7f, 0.9f) }, MaterialOverride = hm, Position = new Vector3(0, 1.5f, -1.2f), Rotation = new Vector3(-0.5f, 0, 0) });
        for (int i = 0; i < 4; i++) _horse.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.18f, 0.9f, 0.18f) }, MaterialOverride = hm, Position = new Vector3(i % 2 == 0 ? 0.25f : -0.25f, 0.45f, i < 2 ? -0.8f : 0.8f) });
    }

    /// <summary>
    /// World Lab (scripts/dev/WorldLab.cs): the drawn hero made again from data/avatar.json (KayKit model, chibi proportions, height) with
    /// the same gear. The invisible HeroRig, the camera and the body stay. False when there is no character model.
    /// </summary>
    public bool RebuildAvatar()
    {
        if (!Avatar.Available || _av == null || !IsInstanceValid(_av)) return false;
        var old = _av; _av = null; _feet = null;
        old.GetParent()?.RemoveChild(old); old.QueueFree();
        var ap = Races.Look(Game.D); _av = new Avatar { Name = "Avatar", Scale = new Vector3(1 / ap.Bulk, 1 / ap.Height, 1 / ap.Bulk) };
        _rig.AddChild(_av); _av.Build(ap, Game.D.Name); _av.OwnHeadLayer = true; HideRig();
        _feet = FootPlant.Attach(_av, GetRid());
        if (_feet != null) _feet.Stepped = at => { float sp = new Vector2(Velocity.X, Velocity.Z).Length(); if (sp > .6f && IsOnFloor() && !Mounted) { Sfx.Step(at, this, sp); Rig?.StepBob(); } };
        _gearSig = ""; RefreshWeapon();
        return true;
    }

    string _gearSig = "", _atkClass = "";
    /// <summary>Rebuilds the visible gear when anything equipped changes (weapon, shield, armor, helmet, gloves, boots, trinket).</summary>
    void RefreshWeapon()
    {
        var d = Game.D; var sig = d.WType();
        foreach (var s in PlayerStats.Slots) { var it = d.Eq.GetValueOrDefault(s); sig += "|" + (it == null ? "-" : it.Name + it.Rar + it.Up + it.Glow + it.Size + it.Wt + (it.Forge == null ? "" : "#" + it.Forge.GetHashCode()) + (it.Ins == null ? "" : "r" + string.Join(",", it.Ins))); }   // (A-11 size, A-12 off-hand weapon, forged designs, inscription runes)
        if (sig == _gearSig) return; _gearSig = sig; _offSwing = false;
        // the weapon class's basic attack goes on the attack button automatically (data/attacks.json)
        string wt = d.WType();
        if (wt != _atkClass && Attacks.HasStyle(wt))
        {
            bool first = _atkClass != ""; _atkClass = wt; var b = Attacks.Build(wt); _combo = 0; _comboT = 0; _hasQueue = false;   // a click buffered for the old weapon does not carry over
            if (first) Ui.Note($"{Attacks.StyleName(wt)} on {Inputs.KeyOf(Inputs.Attack)}: {string.Join(" > ", b.Chain.Select(s => Attacks.Step(wt, s)?.Name ?? s))}  ({Inputs.KeyOf(Inputs.AttacksUi)} to edit)", new Color(1f, .85f, .5f));
        }
        _rig.ApplyGear(d);
        _trail.Base = _rig.BladeBase; _trail.Tip = _rig.BladeTip; _trail.Col = Weapons.Get(d.WType()).Trail;
        if (_av != null)
        {
            HideRig();
            _av.Dress(s => d.Eq.GetValueOrDefault(s), d.WType(), Classes.Get(d.Class).Tunic);
            if (_av.BladeTip != null) { _trail.Base = _av.BladeBase; _trail.Tip = _av.BladeTip; }
            if (d.Weapon is { } wi && GearFx.Get(wi.Elem) is { } el) _trail.Col = el.Col;   // elemental weapons swing in their element's colour
        }
    }
    Avatar? _av; int _atkSerial, _avAtk, _castSerial, _avCast; bool _avRolling;
    /// <summary>The bow stays at the ready (raised, an arrow nocked) until this Game.PlayTime; the shot started from it.</summary>
    double _bowReadyUntil; bool _bowFromReady;
    /// <summary>For test bots: the clip the model is playing and the model's facing (radians).</summary>
    public Avatar? Av => _av; public string AvClip => _av?.Cur ?? ""; public float ModelYaw => _modelYaw; public bool Backpedal => _backpedal;
    /// <summary>The way the hero faces, flat.</summary>
    public Vector3 Facing() => new(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw));
    bool _backpedal;
    /// <summary>Hides the procedural hero meshes when the model is drawn (HeroRig still runs for hand targets).</summary>
    void HideRig() { void H(Node n) { foreach (var c in n.GetChildren()) { if (c == _av) continue; if (c is GeometryInstance3D g) g.Visible = false; H(c); } } H(_rig); }
    bool HasShield => Game.D.Eq.GetValueOrDefault("shield") is { } shi && shi.Slot != "weapon" && Weapons.Get(Game.D.WType()).Hands < 2;   // (an off-hand weapon is not a shield: A-12, PlayerDual.cs)
    /// <summary>The weapon class swinging: the off-hand weapon's during its swings (A-12), else the main weapon's.</summary>
    WeaponDef W => OffNow ? Weapons.Get(OffItem!.Wt ?? "sword") : Weapons.Get(Game.D.WType());
    bool Ranged => W.Ranged;

    void UseStamina(float n) { St = Mathf.Max(0, St - n); _stLockT = 0.7f; }

    // ------------------------------------------------------------------ progression
    public void AddXp(int xp, Vector3 at)
    {
        int ups = Game.D.GainXp(xp);
        FloatText.Spawn(this, at + new Vector3(0, 1.2f, 0), "+" + xp + " xp", new Color(0.6f, 0.9f, 1f), 0.8f);
        if (ups > 0)
        {
            Hp = Game.D.MaxHp(); Mp = Game.D.MaxMp(); St = Game.D.MaxSt();
            FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.6f, 0), "LEVEL UP " + Game.D.Level, new Color(1, 0.85f, 0.3f), 1.4f);
            Ui.Banner("Level " + Game.D.Level, $"+{Progression.AttrPerLevel * ups} attribute, +{Progression.RankPerLevel * ups} skill, +{Progression.TreePerLevel * ups} skill tree points"); Sfx.Play("level");
            Fx.Ring(GlobalPosition, 4f, new Color(1, 0.85f, 0.3f), 0.7f);
        }
        Game.Notify();
    }

    // ------------------------------------------------------------------ damage in
    float _pdT, _pdCd;   // perfect dodge: counter window left, cooldown left (real seconds)
    float _rollTrailT; bool _rollPd; Vector3 _rollFrom;   // roll smoke trail timer, perfect-dodge tint flag, roll start position
    void PerfectDodge()
    {
        double now = Time.GetTicksMsec() / 1000.0; if (now < _pdCd) return;
        _rollPd = true; Fx.Ring(_rollFrom + Vector3.Up * .1f, 2.2f, new Color(.85f, .95f, 1f), .3f);
        _pdCd = (float)now + Tune.F("perfectDodge.cooldown", 2f); _pdT = Tune.F("perfectDodge.counterTime", 1.2f);
        Feel.SlowMo(Tune.F("perfectDodge.slowScale", .35f), Tune.F("perfectDodge.slowTime", .35f));
        Ui.Flash(new Color(.85f, .95f, 1f)); Sfx.Play("block");
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.3f, 0), "Perfect dodge!", new Color(.8f, .95f, 1f), 1.3f);
        if (Tune.F("afterImage.perfect", 1) > .5f) AfterImage.Trail(_av, Tune.F("afterImage.perfectTime", .3f));   // ghosts through the rest of the dodge (AfterImage.cs)
    }

    public void TakeHit(HitInfo h)
    {
        if (Dead || World.Shifting || _moveT > 0 || Admin.God) return;   // Admin.God: /god (F-42)
        if (BackstabImmune) return;   // the backstab cinematic: nothing new lands (statuses from before it still tick, Statuses.Tick)
        if (h.Attacker is Enemy byFoe) PetWorld.HeroHitBy(byFoe);   // a defensive pet answers whoever strikes its master
        if (IFrames) { if (h.Attacker is Enemy dg) Dodged(dg); return; }
        if (h.Attacker is Enemy gk && gk.Type == "goblinKing") GoblinKing.HeroHit(gk, this);   // the Goblin King's blows steal gold (GoblinKing.cs)   // only the dodge's invincible window (PlayerCombat.cs): a blow before or after it lands
        if (MergeTakeHit(h)) return;   // Soul Merge: the blow lands on the pet's health pool, not the hero (PlayerPetMerge.cs)
        if (CorgiTakeHit(h)) return;   // the corgi form's own health; nothing lands during the devour cutscene (PlayerCorgi.cs)
        var D = Game.D; var TS = Game.TS;
        // evade: a clean dodge (Halfling, Ranger passives)
        if (GD.Randf() < Mathf.Clamp(TS["evade"], 0, 60) / 100f) { FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.2f, 0), "Evade", new Color(.75f, .95f, 1f), .9f); _inv = .15f; return; }
        // physical damage against defense; other types against magic resist (half defense + mr), then the per-type resistance (capped at 75%)
        // armor is measured against the attacker's level (data/progression.json scaling.armor), so it keeps its value without stacking to immunity
        int atkLvl = h.Attacker is Enemy al && IsInstanceValid(al) ? al.Level : Mathf.RoundToInt(Progression.RefLevel());
        float baseDmg = h.Damage * DamageMath.HeroTakenMul(D, h.Type, atkLvl);   // (the formula the Character window shows: DamageMath.cs)
        if (h.Attacker is Enemy ae && IsInstanceValid(ae) && !ae.Dead) Targeting.NoteHostile(ae);   // auto target "monsters that hit you"
        baseDmg *= Statuses.TakenMul;
        if (h.Attacker is Enemy src && IsInstanceValid(src)) baseDmg *= src.Status.DealtMul;
        var toSrc = h.From - GlobalPosition; toSrc.Y = 0;
        float srcYaw = Util.YawTo(toSrc.X, toSrc.Z);
        bool front = toSrc.LengthSquared() < 0.01f || Mathf.Abs(Util.AngDiff(_modelYaw, srcYaw)) < 1.25f;
        float dmg = baseDmg; var away = -toSrc; away.Y = 0;
        if (_blocking && front && !h.NoBlock)
        {
            var shieldPos = GlobalPosition + new Vector3(0, 1.3f, 0) + new Vector3(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw)) * 0.7f;
            if (_blockT < _parryWin && h.Attacker is Enemy en && !h.IsProjectile)   // (A-12: longer with crossed blades; shorter when the guard is spammed, GuardSpamTick)
            {
                en.Parried(); _inv = 0.3f; _blockHitSerial++;   // the attacker reels; a humanoid is open to a riposte (Enemy.Parried, EnemyStrike.cs)
                Sfx.Play("block"); Inputs.Rumble(.6f, .8f, .2f); _riposteT = Tune.F("guard.riposteTime", 1.5f);
                FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.3f, 0), "Parry!", new Color(1, 0.88f, 0.5f), 1.3f);
                Fx.Burst(shieldPos, new Color(1, .97f, .8f), (int)Tune.F("guard.parrySparks", 22f), 6f, 0.4f, 0.08f);
                Feel.HitStop(Tune.F("guard.hitStop", .04f) * 1.5f);
                LifeSkills.Award("blocking", 4);   // F-25: a parried monster blow
                RuneEvent("parry", en);   // trigger runes (TriggerRunes.cs)
                return;
            }
            float red = GuardRed();   // shield: clamp(0.55 + shield def x 0.03 + block%, 0.5, 0.92); two weapons: the crossed-blades guard (PlayerDual.cs); else the weapon's (PlayerCombatBackstab.cs)
            _blockHitSerial++; dmg = baseDmg * (1f - red); UseStamina(GuardStCost(h)); Sfx.Play("block"); Inputs.Rumble(.3f, .15f, .1f);
            Fx.Burst(shieldPos, new Color(1, .95f, .8f), (int)Tune.F("guard.sparks", 10f), 4f, 0.25f, 0.05f);
            Feel.HitStop(Tune.F("guard.hitStop", .04f));
            if (h.Attacker is Enemy && h.Damage > 0) LifeSkills.Award("blocking", 2);   // F-25: a monster blow blocked
            RuneEvent("block", h.Attacker as Enemy);   // trigger runes (TriggerRunes.cs)
            if (away.LengthSquared() > 0.001f) _hitKb += away.Normalized() * Tune.F("guard.pushBack", .3f) * 1.4f;
            if (St <= 0) { _blocking = false; _stagger = Tune.F("guard.breakStagger", 1.1f); _hurtKind = "guardBreak"; _hurtSerial++; _atkT = 0; Inputs.Rumble(.7f, .8f, .3f); FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.3f, 0), "Guard broken", new Color(1, 0.6f, 0.45f)); }
        }
        else
        {
            Sfx.Voice("hurt", 1f, Creator.VoicePitch(Game.D.Look)); Inputs.Rumble(.35f, h.Stagger || h.Stun > 0 ? .9f : .45f, h.Stagger || h.Stun > 0 ? .3f : .16f);
            // the blow lands on the body: a real shove, a stagger long enough for the hit clip, a spark where it struck
            var hitDir = toSrc.LengthSquared() > .001f ? toSrc.Normalized() : Vector3.Forward;
            // only abilities (slams, blasts, skills that stun or knock back) stagger: a shove, the flinch clip, and whatever the hero was doing is interrupted.
            // Ordinary blows just hurt: the spark shows where they struck, attacks and casts carry on.
            // Dark Souls poise (PlayerCombat.cs): every blow wears it; when it breaks the hero staggers by direction and strength (hyper-armour
            // on heavy swings soaks most of it). Abilities that stun still stagger outright, except through hyper-armour.
            bool broke = HeroPoiseHit(h, baseDmg);
            bool stagger = (((h.Stagger || h.Stun > 0) && !Hyper()) || broke) && Game.TS["ccImmune"] <= 0;   // Unbreakable Will: no flinch
            if (stagger)
            {
                if (!broke) _hurtKind = h.Knock >= 8f ? "hitHeavy" : "hit";
                if (away.LengthSquared() > 0.001f) _hitKb += away.Normalized() * Mathf.Max(h.Knock * .9f, _hurtKind == "hitHeavy" ? Tune.F("poise.knockback", 5f) : 0f);
                _stagger = Mathf.Max(_stagger, Mathf.Max(h.Stun, _hurtKind == "hitHeavy" ? Tune.F("poise.staggerHeavy", .8f) : Tune.F("poise.staggerLight", .45f))); _hurtSerial++;
                if (_hurtKind == "hitHeavy" && _av != null && _av.HasClip("getUp")) _stagger = Mathf.Max(_stagger, Tune.F("poise.knockDown", .7f) + Tune.F("poise.getUp", .9f));   // the fall, then the get-up
                _atkT = 0; CancelCast(); EndSweep();
            }
            SpellFx.Play("hit_spark", GlobalPosition + new Vector3(0, 1.25f, 0) + hitDir * .3f, stagger ? 1.6f : 1f);
        }
        // mana shield: 35% of the blow is paid from mana; mana stayed on the old number scale, so a point of damage costs 1 / Scale mana (as before the x0.4 rescale)
        if (TS.Has("manaShield") && Mp > 0) { float s = DamageMath.Scale, m = Mathf.Min(Mp, dmg * 0.35f / s); Mp -= m; dmg -= m * s; }
        if (TS["thorns"] > 0 && h.Attacker is Enemy te && !h.IsProjectile && te.GlobalPosition.DistanceTo(GlobalPosition) < 6f)
            te.TakeHit(new HitInfo { Damage = h.Damage * TS["thorns"] / 100f, From = GlobalPosition, IsPlayer = true, Attacker = this });
        UndertowCheck(dmg);   // Tidebreaker: a shield of water before a blow drops us low (PlayerRaidPerks.cs)
        if (Ward > 0 && dmg > 0)
        {
            // a shield (Stoneskin, Aegis Chorus) soaks the blow first
            float soak = Mathf.Min(Ward, dmg); Ward -= soak; dmg -= soak;
            if (dmg <= .5f) { FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.1f, 0), "Absorbed " + Mathf.RoundToInt(soak), new Color(.7f, .9f, 1f), .7f); _inv = .2f; Fought(); return; }
        }
        int final = Mathf.Max(1, Mathf.RoundToInt(dmg));
        Hp -= final; _inv = 0.2f; Fought();
        if (h.Attacker is Enemy) Durability.ArmorHit(D, _blocking && front && !h.NoBlock);   // A-13: armor wears per blow taken
        Flag.Event($"took {final} {h.Type} ({h.Damage:0} before armor, {100f * final / Mathf.Max(1, D.MaxHp()):0}% of max hp) from {(h.Attacker is Enemy fe && IsInstanceValid(fe) ? fe.Def.N + " Lv" + fe.Level : "?")}{(_blocking ? ", blocked" : "")}, hp left {Mathf.Max(0, Hp):0}");
        // the attacker's on-hit statuses (tenacity shortens them), then "when hit" triggers
        if (h.Statuses != null) foreach (var (id, chance, durMul, pow) in h.Statuses) if (GD.Randf() < chance) Statuses.Add(id, durMul, pow, h.Damage, TS["tenacity"]);
        TriggerAuto("hit");
        bool hard = h.Stagger || h.Stun > 0;
        Rig?.Shake(hard ? 0.18f : 0.07f); if (hard) Feel.HitStop(Feel.Taken);
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.1f, 0), "-" + final, h.Type is "physical" or "" ? new Color(1, 0.4f, 0.35f) : Dmg.TypeColor(h.Type).Lerp(new Color(1, .3f, .3f), .3f));
        if (Hp <= 0 && !DuelSave())
        {
            if (TS.Has("undying") && World.Clock > _undyReady)
            {
                Hp = Mathf.Max(1, D.MaxHp() * 0.3f); _undyReady = World.Clock + 180f; _inv = 2f;
                Ui.Note("Undying: you refuse to fall", new Color(1, 0.85f, 0.3f)); Fx.Ring(GlobalPosition, 5f, new Color(1, 0.85f, 0.3f), 0.6f);
            }
            else Die();
        }
    }

    void Die()
    {
        Hp = Mathf.Max(0, Hp);   // the killing blow can overshoot: the bar and numbers never show negative health (autoplay: -2)
        Flag.Event("DIED"); CancelChannel(); CancelCast(); Dead = true; Durability.Death(Game.D);   // A-13: a death wears everything worn a little
        Statuses.Clear(); Flying = false;   // death cleanses: nothing burns or slows the hero after respawning
        FormRevert(true);   // A-16: death ends an animal or spirit form (PlayerForm.cs)
        CorgiOnDeath();     // a death in the corgi form loses the corgi (PlayerCorgi.cs)
        _deathRate = (float)GD.RandRange(Tune.F("death.rateMin", .85f), Tune.F("death.rateMax", 1.15f)); _deathBlend = (float)GD.RandRange(Tune.F("death.blendMin", .1f), Tune.F("death.blendMax", .25f));
        Hp = 0; _deadT = 0; _atkT = 0; _blocking = false; _bsT = 0; EndSweep(); if (Mounted) ToggleMount(true); if (InBoat != null) LeaveBoat(); Breath = MaxBreath;
        if (LairRules) Ui.Note($"You are down. A party member can revive you; press {Inputs.KeyOf(Inputs.Use)} to give up.", new Color(1f, .7f, .5f));
        Sfx.Voice("die", 1f, Creator.VoicePitch(Game.D.Look));   // the hero's chosen voice (F-36)
        if (Arenas.Active) Arenas.OnPlayerDeath();
    }

    public void Revive(Vector3 pos)
    {
        Dead = false; Statuses.Clear(); _stagger = 0; Hp = Game.D.MaxHp(); Mp = Game.D.MaxMp(); St = Game.D.MaxSt(); _model.Rotation = new Vector3(0, _modelYaw, 0);
        GlobalPosition = pos; Velocity = Vector3.Zero; _inv = 2f;
        ResetActions(); _grabBy = null; Flying = false;   // nothing from before the death carries over (a stuck action locked the skills)
    }

    float _liftT, _liftTop;
    /// <summary>Called every physics frame by an updraft the player stands in.</summary>
    public void Lift(float top) { _liftT = .15f; _liftTop = top; }

    public void Teleport(Vector3 pos, float yaw = 0f)
    {
        if (InBoat != null) { if (IsInstanceValid(InBoat)) InBoat.Rider = null; InBoat = null; }   // a long jump leaves the boat behind
        GlobalPosition = pos; Velocity = Vector3.Zero; _kb = Vector3.Zero; _hitKb = Vector3.Zero; _walkV = Vector3.Zero; _hasQueue = false; if (_castT > 0 || _atkSkill != null || _moveT > 0 || _spinLeft > 0) { CancelCast(); _moveT = 0; _moveSkill = null; }   // a leap in flight would drag us back
        if (Rig != null) { Rig.GlobalPosition = pos + new Vector3(0, 1.6f, 0); Rig.Rotation = new Vector3(0, yaw, 0); }
        _modelYaw = yaw;
        ForgetSafeSpot();   // the void rescue's last safe spot belonged to the old place (PlayerSafeMove.cs)
    }

    // ------------------------------------------------------------------ mount
    // ToggleMount, the mount's speed / gallop / jump / flight and its model: PlayerMount.cs (A-19: the horse and pets share one path)

    // ------------------------------------------------------------------ aiming
    public (Vector3 point, Enemy? enemy) AimPoint(float maxDist)
    {
        // a lock (Tab) always wins; the auto target only when it sits near the reticle (aim assist), so shots never leave the reticle for a foe off to the side
        if (Targeting.Current is Enemy lt && IsInstanceValid(lt) && !lt.Dead) return (lt.GlobalPosition + new Vector3(0, lt.HeightM() * .55f, 0), lt);
        if (Rig == null) return (GlobalPosition + new Vector3(0, 1.4f, 0) + new Vector3(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw)) * maxDist, null);
        // the ray through the HUD reticle (BlockAim.Reticle: the same screen point the crosshair is drawn at; ProjectRay includes the
        // over-the-shoulder HOffset/VOffset), so what the reticle covers is what shots and spells fly to
        var cam = Rig.Camera; var mid = BlockAim.Reticle(cam.GetViewport()); var from = cam.ProjectRayOrigin(mid); var dir = cam.ProjectRayNormal(mid).Normalized();
        if (Targeting.Soft is Enemy st && IsInstanceValid(st) && !st.Dead)
        {
            var sp = st.GlobalPosition + new Vector3(0, st.HeightM() * .55f, 0);
            if (dir.AngleTo(sp - from) < Mathf.DegToRad(Inputs.UsingPad ? 9f : 5f)) return (sp, st);
        }
        // start the ray level with the hero: walls, leaves and ground between the camera and the hero would otherwise catch it and the
        // shot would fly backwards to them
        float skip = Mathf.Max(0f, (GlobalPosition + new Vector3(0, 1.2f, 0) - from).Dot(dir) - .3f);
        from += dir * skip;
        var q = PhysicsRayQueryParameters3D.Create(from, from + dir * maxDist, 3);
        q.Exclude = new Godot.Collections.Array<Rid> { GetRid() };
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(q);
        if (hit.Count > 0) return ((Vector3)hit["position"], hit["collider"].As<GodotObject>() as Enemy);
        return (from + dir * maxDist, null);
    }

    /// <summary>
    /// Where shots and spells leave from: the casting hand. Every ranged clip (spell cast, bow aim and release) reaches out with the
    /// left hand, and bows and wands are held in it, so it is the left hand a little ahead of the fingers.
    /// </summary>
    Vector3 MuzzlePos()
    {
        var fw = new Vector3(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw));
        // bows: the arrow rest on the held bow (just above the grip hand), not the pistol hand position
        if (_av != null && !Mounted && W.Id == "bow" && _av.BowNock() is { } nk && nk.DistanceTo(GlobalPosition) < 2.5f) return nk;
        bool leftHand = !(W.Shot != null && !W.LeftHand) || OffNow;   // A-11: crossbows, javelins and knives leave the right hand (the off hand is the left)
        if (_av != null && !Mounted && _av.HandPos(leftHand) is { } h && h.DistanceTo(GlobalPosition) < 2.5f) return h + fw * .25f;
        return GlobalPosition + new Vector3(0, 1.45f + (Mounted ? _mountY : 0f), 0) + fw * 0.6f;
    }
    /// <summary>World direction the bow pose aims (from the shoulders to the aim point; pitch kept within 50 degrees).</summary>
    Vector3 BowAim()
    {
        var (tp, _) = AimPoint(80f); var d = tp - (GlobalPosition + new Vector3(0, 1.45f, 0));
        var fw = new Vector3(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw));
        if (d.LengthSquared() < .01f) return fw;
        d = d.Normalized(); float flat = new Vector2(d.X, d.Z).Length(); float pitch = Mathf.Clamp(Mathf.Atan2(d.Y, flat), -.87f, .87f);
        return fw * Mathf.Cos(pitch) + Vector3.Up * Mathf.Sin(pitch);   // along the body's facing, so the arms never twist across it
    }

    // ------------------------------------------------------------------ attacks
    bool TryAttack(bool power)
    {
        // a swing that just ended starts its recovery first (input is read before the attack timeline each frame)
        if (_atkT <= 0 && _recPending > 0) { _recT = _recDur = _recPending; _recPending = 0; _recClip = _step?.Rec ?? ""; }
        if (Dead || _atkT > 0 || _rollT > 0 || _bsT > 0 || _stagger > 0 || _castT > 0 || _recT > 0 || _chOn) return false;   // _recT: still recovering from a heavy swing; _chOn: channelling a spell (PlayerChannel.cs)
        if (Mounted) { Ui.Note("Dismount to fight (T)", new Color(0.7f, 0.8f, 1)); return false; }
        // A-12 dual wield: light attacks alternate main hand (even steps) and off hand (odd steps); each hand walks its own weapon class's chain.
        // Power attacks always use the main hand. (PlayerDual.cs, data/weapons.json "dual")
        var mainW = Weapons.Get(Game.D.WType()); var offIt = OffItem; var offW = offIt != null ? Weapons.Get(offIt.Wt ?? "sword") : null;
        int chainLen = offW != null ? 2 * Mathf.Max(ChainLenOf(mainW), ChainLenOf(offW)) : ChainLenOf(mainW);
        int next = power ? 0 : _comboT > 0 ? (_combo + 1) % Mathf.Max(1, chainLen) : 0;
        bool off = offW != null && !power && (next & 1) == 1;
        var w = off ? offW! : mainW; bool ranged = w.Ranged; var swingIt = off ? offIt : Game.D.Weapon;
        float cost = ranged ? (power ? Tune.F("stamina.heavyRanged", 16) : Tune.F("stamina.lightRanged", 7)) : (power ? Tune.F("stamina.heavyMelee", 26) : Tune.F("stamina.lightMelee", 9)) * (w.Hands > 1 ? Tune.F("stamina.twoHandedMul", 1.25f) : w.Id == "unarmed" ? Tune.F("stamina.unarmedMul", .55f) : w.Light ? Tune.F("stamina.daggerMul", .6f) : 1f);   // data/tuning.json "game.stamina"
        if (offW != null) cost *= Weapons.Dual("staminaMul", .9f);
        if (St < Tune.F("stamina.minToAct", 1f))   // out of stamina: no swing (any stamina left allows one, Dark Souls style)
        {   // one message at a time: queued and repeated presses used to stack several on top of each other
            if (Time.GetTicksMsec() - _noStMsg > 1000) { _noStMsg = Time.GetTicksMsec(); FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.2f, 0), "Out of stamina", new Color(0.6f, 0.8f, 1f), 0.8f); }
            return false;
        }
        // the basic attack of the equipped weapon class (data/attacks.json): light attacks walk the player's chain, power attacks reset it
        _combo = next; _offSwing = off; int ci = offW != null ? next / 2 : next;   // dual: step ci of the swinging hand's own chain
        if (Attacks.HasStyle(w.Id)) { _step = Attacks.Resolve(w, ci, power); _atk = _step.Def; }
        else { _step = null; _atk = power ? w.Power : w.Combo[Mathf.Min(ci, w.Combo.Count - 1)]; }
        if (off && _step != null && _step.Anim != "" && !ranged && Weapons.DualOffAnims.Count > 0) _step.Anim = Weapons.DualOffAnims[ci % Weapons.DualOffAnims.Count];   // the off hand's own motion
        _atk = Weapons.Sized(_atk, swingIt);   // A-11: the item's size scales this swing's reach and arc (Range now only steers the step-in; the blade's real length hits)
        _aerial = false; bool aerial = AerialOk(w); if (aerial) MakeAerial(w, power);   // in the air: the plunge instead of the chain step (PlayerCombat.cs)
        // critical attacks (PlayerCombat.cs): a parried humanoid in front = riposte, a humanoid not hunting us seen from behind = backstab
        EndSweep(); _critTgt = null; _critKind = "";
        if (!ranged && !power && !aerial && CritTarget(out var ck) is { } ct)
        {
            _critTgt = ct; _critKind = ck; _critMul = ck == "riposte" ? Tune.F("parry.riposteMul", 2.5f) : Tune.F("backstab.mul", 2.2f);
            if (_step != null && Attacks.CritAnim != "") _step.Anim = _bkForce == ct && Avatar.AttackDefs().ContainsKey("backstab") ? "backstab" :Attacks.CritAnim;   // its own animation (the cinematic backstab: AT_Backstab / TH_Backstab; else data/attacks.json critical.anim)
        }
        if (_av != null) { var (tb, tt) = off ? (_av.OffBase, _av.OffTip) : (_av.BladeBase, _av.BladeTip); if (tt != null) { _trail.Base = tb; _trail.Tip = tt; } }   // the trail follows the swinging blade
        UseStamina(cost * (_step?.Stamina ?? 1f));
        _stepPerfect = !power && _combo > 0 && _pressPerfect; _pressPerfect = false;
        if (_combo == 0 || power) _allPerfect = true; else _allPerfect &= _stepPerfect;
        // A-03 weight (data/tuning.json game.attack): every basic swing lasts swingMul x its data duration (more for two-handed weapons and power
        // attacks, see SwingWeight), and the recovery after it (data/attacks.json "recovery") is a real pause. Attack speed (stats, gear, buffs,
        // skills: capped at maxSpeed) shortens both; the weapon's and the step's own speed and the perfect-rhythm bonus shorten the swing.
        float aspd = Mathf.Clamp(Game.D.AtkSpeed(), .2f, Tune.F("attack.maxSpeed", 2.5f));
        Fought(); _atkPower = power; _atkDur = Mathf.Max(Tune.F("attack.minSwing", .2f), _atk.Dur * SwingWeight(w, power) / (aspd * w.Speed * Weapons.SizeSpeed(swingIt) * (_step?.Speed ?? 1f) * (_stepPerfect ? Feel.ComboF("perfectSpeed", 1.1f) : 1f))); _atkT = _atkDur;
        if (_stepPerfect) SpellFx.Play("hit_spark", _trail.Tip?.GlobalPosition ?? GlobalPosition + Vector3.Up, .5f);   // faint gold glint at the blade
        _hitDone = false; _atkSerial++; _rmPrev = 0; _hpT = 0;   // (devloop #18 swallowed this line into the comment above: every attack after the first never landed)
        _recPending = Mathf.Max(Tune.F("attack.minRecover", .1f), (_step?.Recover ?? (power ? .7f : .28f)) / aspd); _stepTotal = _atkDur + _recPending; _comboT = _stepTotal + Tune.F("player.chainWindow", 1.3f);   // recovery counts toward keeping the chain going; then this long to press again before it starts over
        NetAtkAnim = _step != null && _step.Anim != "" ? Avatar.AttackIndex(AtkAnim(_step.Anim)) : 0; NetAtkHit = _atk.Hit * _atkDur;
        float camYaw = Rig?.Yaw ?? _modelYaw; float face = camYaw;
        var tgt = Targeting.Aim; _magnet = null;
        if (tgt != null) { var d = tgt.GlobalPosition - GlobalPosition; face = Util.YawTo(d.X, d.Z); if (!ranged) _magnet = tgt; }
        else if (!ranged)
        {
            // the foe in front within reach + 2.2 m: face it, and step in on it during the wind-up (Magnet)
            float best = _atk.Range + 2.2f;
            foreach (var n in Enemy.All)
            {
                if (n is not Enemy e || e.Dead || !e.Active) continue;
                var d = e.GlobalPosition - GlobalPosition; d.Y = 0; float dd = d.Length() - e.Def.R * e.ScaleF();
                if (dd < best && Mathf.Abs(Util.AngDiff(camYaw, Util.YawTo(d.X, d.Z))) < 1.05f && Melee.Reaches(StandY, HeroHeight, e.GlobalPosition.Y, e.HeightM())) { best = dd; face = Util.YawTo(d.X, d.Z); _magnet = e; }   // A-04: not a foe on a ledge out of reach
            }
        }
        if (_magnet != null && _magnet.GlobalPosition.DistanceTo(GlobalPosition) - _magnet.Def.R * _magnet.ScaleF() > _atk.Range + 2.4f) _magnet = null;
        _modelYaw = face; _spinBase = face;
        if (_critTgt != null)
        {   // the locked blow: face the foe, close in, hold it there, untouchable while it plays
            var cd = _critTgt.GlobalPosition - GlobalPosition; _modelYaw = _spinBase = Util.YawTo(cd.X, cd.Z); _magnet = _critTgt;
            _critTgt.Stun(_atkDur + Tune.F("parry.critHold", .4f)); _inv = Mathf.Max(_inv, _atkDur);
        }
        Sfx.Weapon(w.Id, "swing");   // the weapon type's own swing (data/weapons.json "sfx"): blade whoosh, heavy whoosh, bow creak...
        AerialBegin();   // an aerial attack: its hold point and spin (PlayerCombat.cs)
        return true;
    }

    /// <summary>A-03: how much longer a basic swing of this weapon lasts than its data duration (data/tuning.json game.attack).</summary>
    public static float SwingWeight(WeaponDef w, bool power)
    {
        float k = Tune.F("attack.swingMul", 1.65f);
        k *= w.Ranged ? Tune.F("attack.rangedSwingMul", .8f) : w.Hands > 1 ? Tune.F("attack.twoHandedSwingMul", 1.12f) : w.Light ? Tune.F("attack.lightWeaponSwingMul", .92f) : 1f;
        return power ? k * Tune.F("attack.powerSwingMul", 1.1f) : k;
    }
    /// <summary>A-03: how long a press made during a swing waits for the swing and its recovery to end (the input buffer), in seconds.</summary>
    float QueueWait() => Mathf.Max(0.3f, Mathf.Min(_atkT, Tune.F("attack.bufferSwing", 1.2f)) + Mathf.Max(_recT, _recPending) + .15f);

    /// <summary>
    /// Melee step-in: during the wind-up the hero closes on the chosen foe to the swing's sweet spot (60% of its reach from the
    /// foe's edge), arriving at the impact frame, and keeps facing it. Swings at the edge of range connect instead of whiffing.
    /// </summary>
    bool Magnet(float prog, float dt, ref Vector3 v)
    {
        if (_magnet == null || !IsInstanceValid(_magnet) || _magnet.Dead || _atk == null || prog >= _atk.Hit) return false;
        var d = _magnet.GlobalPosition - GlobalPosition; d.Y = 0; float edge = d.Length() - _magnet.Def.R * _magnet.ScaleF();
        _modelYaw = Mathf.LerpAngle(_modelYaw, Util.YawTo(d.X, d.Z), 1f - Mathf.Exp(-18f * dt)); _spinBase = _modelYaw;
        // stand where the real blade reaches (hitbox), not at the old reach number; the step-in moves the body only, it never lands a blow
        float want = MeasureGap(), gap = edge - want; if (gap <= .05f) return false;   // the weapon's measure (PlayerCombat.MeasureGap), not a share of a reach number
        if (gap > Tune.F("hitbox.magnetMax", 1.8f) && _critTgt != _magnet) return false;   // too far to close in one swing: no lunge across the room
        float left = Mathf.Max(.04f, (_atk.Hit - prog) * _atkDur), sp = Mathf.Min(gap / left, Tune.F("hitbox.magnetSpeed", 6f));
        var dir = d.Normalized(); v.X = dir.X * sp; v.Z = dir.Z * sp; return true;
    }

    // (the melee hit itself: the swept blade hitbox in PlayerCombat.cs BeginSweep / SweepTick / HitEnemy / EndSweep)
    /// <summary>Critical hit flourish (numbers in feel.json "crit"): body flash, gold sparks + streak, metallic layer, slow-mo and bigger kick on kills.</summary>
    void CritFx(Enemy e, Vector3 pt, Vector3 dir)
    {
        float Cf(string k, float def) { using var doc = JsonUtil.Load("res://data/feel.json"); return doc.RootElement.TryGetProperty("crit", out var c) ? JsonUtil.F(c, k, def) : def; }
        e.Flash(Cf("flash", .06f));
        Vfx.Sparks(pt, Vfx.Ramp((0, new Color(1, .98f, .85f)), (.4f, new Color(1, .8f, .3f)), (1, new Color(1, .6f, .1f, 0))), (int)Cf("sparks", 14), Cf("sparkSpeed", 11f), .3f, .12f, -5f, true, 35f, dir, .05f, "spark");
        var mat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, BlendMode = BaseMaterial3D.BlendModeEnum.Add, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(1, .92f, .6f, 1), CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var streak = new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(Cf("streakLen", 1.2f), .06f), Orientation = PlaneMesh.OrientationEnum.Z }, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        GetParent().AddChild(streak); streak.GlobalPosition = pt;
        streak.LookAtFromPosition(pt, pt + dir, Vector3.Up); streak.RotateObjectLocal(Vector3.Up, Mathf.Pi / 2);   // quad's long axis (local X) along the swing
        var tw = streak.CreateTween(); tw.TweenProperty(mat, "albedo_color:a", 0f, Cf("streakTime", .12f)); tw.TweenCallback(Callable.From(streak.QueueFree));
        Sfx.Weapon(W.Id, "hit", 1f, Cf("hitPitch", 1.05f)); Sfx.Play("block", Cf("clashVol", .7f), Cf("clashPitch", 1.6f));
        if (e.Dead)
        {
            Feel.SlowMo(Cf("killSlowScale", .25f), Cf("killSlowTime", .12f));
            Rig?.Kick(dir, Cf("killKick", .22f), true);
        }
    }

    /// <summary>Hand poses for the current attack at progress p (0..1): rest -> wind-up -> mid-swing -> follow-through.</summary>
    HandPose AttackPose(AttackDef a, HandPose rest, float p)
    {
        if (a.Keys.Length < 3) return rest;
        static float S(float t) => t * t * (3 - 2 * t);
        if (p < a.Wind) return HandPose.Lerp(rest, a.Keys[0], S(p / Mathf.Max(.01f, a.Wind)));
        float q = (p - a.Wind) / Mathf.Max(.01f, 1 - a.Wind);
        float strikeEnd = Mathf.Clamp((a.Hit - a.Wind) / Mathf.Max(.01f, 1 - a.Wind) * 1.6f, .3f, .85f); // fast through the hit, then ease out
        if (q < strikeEnd) { float u = S(q / strikeEnd); return u < .5f ? HandPose.Lerp(a.Keys[0], a.Keys[1], u * 2) : HandPose.Lerp(a.Keys[1], a.Keys[2], u * 2 - 1); }
        float r = (q - strikeEnd) / (1 - strikeEnd); return HandPose.Lerp(a.Keys[2], rest, S(Mathf.Clamp(r * 1.3f - .3f, 0, 1)));
    }

    void FireWeapon()
    {
        var D = Game.D; var TS = Game.TS; var fw = W; string wt = fw.Id;   // (A-12: the off-hand weapon's class during its swings)
        var origin = MuzzlePos(); var (target, _) = AimPoint(80f);
        var dir = (target - origin).Normalized();
        // converge from the hand on the point under the reticle; a point beside or behind the hand (a wall right at the hero) would send
        // the shot sideways, so then it flies along the view instead
        if (Rig != null && Targeting.Current == null) { var camFwd = -Rig.Camera.GlobalTransform.Basis.Z; if (dir.Dot(camFwd) < .3f) dir = camFwd; }
        float aimDist = Mathf.Max(1f, (target - origin).Length());
        bool crit = GD.Randf() < D.CritChance() + (fw.Crit + (_atk?.CritBonus ?? 0)) / 100f; float dmg = SwingDmg * (float)GD.RandRange(0.9, 1.1) * (crit ? D.CritMult() : 1f) * RiposteMul();   // a riposte after a parry also works for bows and wands
        // the chain step (data/attacks.json): damage, shots in a fan, piercing, blast radius, statuses
        // magic shots take the weapon's element colour, else its type's trail colour; Muzzle() flashes at the casting hand
        Color tint = GearFx.Get(SwingElem)?.Col ?? Weapons.Get(wt).Trail;
        var st = _step; float sm = st != null && st.Id != "power" ? st.Def.Dmg : 1f; int shots = st?.Shots ?? 1; float spreadR = Mathf.DegToRad(st?.Spread ?? 0); bool sPierce = st?.Pierce ?? false;
        void Shoot(string kind, Vector3 d, float speed, float pdmg, float life, bool pierce, float aoe = 0, bool big = false)
        {
            // arrows fall (Projectile: 7 m/s/s): lifted by just the drop over their flight time, so they land on the reticle at any range
            var p = Projectile.Spawn(kind, 'p', origin, d * speed + (kind == "arrow" ? Vector3.Up * Mathf.Min(3.5f * aimDist / Mathf.Max(1f, speed), 8f) : Vector3.Zero), pdmg, life, crit, pierce, aoe, big, kind == "bolt" && !big ? tint : null);
            if (st != null && st.Status.Count > 0) p.Statuses = st.Status;
            if (fw.Shot != null && fw.OnHit.Count > 0)
            {   // A-11: thrown and mechanical weapons carry their type's on-hit statuses on the missile
                var l = new List<(string id, float chance)>(p.Statuses ?? new()); foreach (var kv in fw.OnHit) l.Add((kv.Key, kv.Value * (_atkPower ? 1.5f : 1f))); p.Statuses = l;
            }
            p.Wpn = wt;   // its hit / miss sounds come from the weapon type
        }
        void Muzzle(bool big)
        {
            var mc = big ? new Color(1f, .6f, .2f) : tint;
            Vfx.Sparks(origin, Vfx.Ramp((0, new Color(mc.Lerp(Colors.White, .75f), 1)), (.35f, new Color(mc, .85f)), (1, new Color(mc, 0))), big ? 14 : 9, big ? 3.5f : 2.6f, big ? .26f : .18f, big ? .38f : .24f, 0f, true, 35f, dir, .05f);
            Vfx.Sparks(origin, Vfx.Ramp((0, new Color(1, 1, 1, .9f)), (1, new Color(mc, 0))), 1, .01f, big ? .16f : .1f, big ? .9f : .55f, 0f, true, 0f, dir, 0f);   // the bright pop itself
            Vfx.Flash(origin, mc, big ? 2.2f : 1.4f, big ? 4.5f : 3f, .12f);   // unshadowed, gone in 0.12 s
        }
        Vector3 Fan(int k, int n) => n <= 1 ? dir : dir.Rotated(Vector3.Up, (k / (float)(n - 1) - .5f) * Mathf.Max(spreadR, .11f * (n - 1)));
        Durability.Shot(SwingItem);   // A-13: a ranged weapon wears per shot
        if (fw.Shot is { } sd && wt is not ("bow" or "wand" or "staff"))
        {
            // A-11: crossbow bolts, javelins, throwing knives (data/weapons.json type "shot"): the power attack's damage factor, speed, piercing and fan come from data
            int n = Mathf.Max(shots, _atkPower ? sd.PowerShots : 1); if (_atkPower && sd.PowerSpread > 0 && spreadR <= 0) spreadR = Mathf.DegToRad(sd.PowerSpread);
            float pd = dmg * sm * (_atkPower ? fw.Power.Dmg : 1f);
            for (int k = 0; k < n; k++) Shoot(sd.Kind, Fan(k, n), _atkPower ? sd.PowerSpeed : sd.Speed, pd, sd.Life, (_atkPower ? sd.PowerPierce : sd.Pierce) || sPierce || TS.Has("pierce"), st != null && st.Aoe > 0 ? st.Aoe : sd.Aoe);
            Sfx.Weapon(wt, "shoot");
        }
        else if (wt == "bow")
        {
            int n = Mathf.Max(shots, TS.Has("multi") ? 3 : 1); float sp = _atkPower ? 64f : 50f, pd = dmg * sm * (_atkPower ? 2f : 1f) * (TS.Has("multi") && shots <= 1 ? 0.55f : 1f);
            for (int k = 0; k < n; k++) Shoot("arrow", Fan(k, n), sp, pd, 2.4f, _atkPower || sPierce || TS.Has("pierce"));
            Sfx.Weapon(wt, "shoot");   // string twang + arrow whoosh
        }
        else if (wt == "wand")
        {
            float cost = (_atkPower ? 8f : 3f) * Mathf.Max(1, shots * .6f); bool ok = Mp >= cost; Mp = Mathf.Max(0, Mp - cost); if (!ok) dmg *= 0.5f;
            for (int k = 0; k < shots; k++) Shoot("bolt", Fan(k, shots), 44f, dmg * sm * (_atkPower ? 1.9f : 1f), 1.6f, sPierce || TS.Has("pierce"), st?.Aoe ?? 0);
            Muzzle(false); Sfx.Weapon(wt, "shoot");
        }
        else
        {
            float cost = (_atkPower ? 16f : 8f) * Mathf.Max(1, shots * .6f); bool ok = Mp >= cost; Mp = Mathf.Max(0, Mp - cost); if (!ok) dmg *= 0.5f;
            float aoe = st != null && st.Aoe > 0 ? st.Aoe : _atkPower ? 3.4f : 2.2f;
            for (int k = 0; k < shots; k++) Shoot("bolt", Fan(k, shots), 28f, dmg * sm * (_atkPower ? 2.6f : 1.35f), 2.2f, false, aoe, true);
            Muzzle(true); Sfx.Weapon(wt, "shoot");
        }
    }

    // ------------------------------------------------------------------ interaction + potions
    bool _useNear;
    void ScanInteract()
    {
        Prompt = ""; var best = InteractFocus.Pick(this);   // in range AND looked at / faced, lit while picked (InteractFocus.cs, data/interact.json)
        // the crosshair on a door, chest or Shadow Frame within reach outranks a thing picked only by angle or facing: one press, one
        // action (lighting a portal beside a smith used to also open his talk window, which then held the hero in place; autoplay round 3)
        if (best != null && !InteractFocus.ByCrosshair && BlockOutranks(InteractFocus.Current)) { InteractFocus.Clear(); best = null; }   // (a nearer person keeps it: PlayerBlocks.BlockOutranks)
        _useNear = best != null;   // something claimed Interact (a gather node leaves Prompt empty): the fishing rod keeps off it
        if (best != null)
        {
            Prompt = best is Gatherable ? "" : "[" + Inputs.KeyOf(Inputs.Use) + "] " + best.Prompt;   // gather nodes show their own world prompt (Gather.cs)
            if (Input.IsActionJustPressed(Inputs.Use)) best.Interact();
        }
        else CookScan();   // by a campfire or a cooking station: Interact cooks (PlayerLife.cs, F-24)
    }

    void UsePotion(bool hp)
    {
        var D = Game.D;
        if (hp) { if (D.HpPot <= 0) { Ui.Note("No health potions", new Color(1, .5f, .5f)); return; } if (Hp >= D.MaxHp()) return; D.HpPot--; float a = D.MaxHp() * Tune.F("player.healthPotion", .5f) * HealIn; Hp = Mathf.Min(D.MaxHp(), Hp + a); FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.2f, 0), "+" + Mathf.RoundToInt(a), new Color(0.5f, 1f, 0.6f)); }
        else { if (D.MpPot <= 0) { Ui.Note("No mana potions", new Color(.5f, .6f, 1f)); return; } if (Mp >= D.MaxMp()) return; D.MpPot--; Mp = Mathf.Min(D.MaxMp(), Mp + D.MaxMp() * Tune.F("player.manaPotion", .6f)); }
        Sfx.Play("heal"); Game.Notify();
    }

    // ------------------------------------------------------------------ flight (Golden Wings, Wings.cs)
    public bool Flying;
    /// <summary>Flying: three times running speed where you steer, hold Jump to climb and Roll to dive; drains stamina like sprinting.</summary>
    void FlyMove(Vector3 dir, float moveMul, bool captured, float dt, ref Vector3 v)
    {
        if (Mounted) { MountFly(dir, moveMul, captured, dt, ref v); return; }   // a flying mount: its own speed and stamina (PlayerMount.cs)
        float speed = RunSpeed * Tune.F("wings.speedMul", 3f) * Wings.SpeedMul * moveMul * Statuses.SpeedMul * (CorgiForm ? CorgiWorld.FlyMul : 1f);   // (the corgi form flies slower, for building)   // Wings.SpeedMul: a raid boss's wings (Sunscale: faster)
        var target = dir * speed; float a = Accel * 1.4f * dt;
        v.X = Mathf.MoveToward(v.X, target.X, a); v.Z = Mathf.MoveToward(v.Z, target.Z, a);
        v.Y += _gravity * dt;   // the wings hold us up: undo this frame's gravity
        float vy = captured && Input.IsActionPressed(Inputs.Jump) ? Tune.F("wings.climb", 9f) : captured && Input.IsActionPressed(Inputs.Roll) ? -Tune.F("wings.dive", 14f) : 0f;
        v.Y = Mathf.MoveToward(v.Y, vy, 30f * dt);
        St = Mathf.Max(0, St - Feel.SprintDrain * Tune.F("wings.drainMul", 1f) * Wings.DrainMul * dt); _stLockT = Mathf.Max(_stLockT, Feel.SprintRegenDelay);
        if (dir.LengthSquared() > .01f) _modelYaw = Mathf.LerpAngle(_modelYaw, Util.YawTo(dir.X, dir.Z), 1f - Mathf.Exp(-8f * dt));
        if (St <= 0) { Flying = false; Ui.Note("Too tired to keep flying", new Color(1f, .7f, .5f)); }
    }

    // ------------------------------------------------------------------ main loop
    /// <summary>Held still (no gravity, no movement) while the loading screen covers a long teleport (LoadScreen.cs).</summary>
    public static bool Frozen;
    public override void _PhysicsProcess(double delta)
    {
        using var _prof = Prof.Scope(Prof.Player);   // frame profiler (Prof.cs; F3, tools/perf.ps1)
        PetWorld.Tick(this, (float)delta);   // the active pet: knock-out timers, spawning it beside us (Pet.cs)
        _sprinting = false;   // A-02: set again below only while the walking code says so
        { float fy = GlobalPosition.Y; StandY = IsOnFloor() || Flying || Swimming || Mounted || _liftT > 0 ? fy : Mathf.Min(StandY, fy); }   // A-04
        if (Frozen) { Velocity = Vector3.Zero; _walkV = Vector3.Zero; return; }
        float dt = (float)delta; var D = Game.D; var TS = Game.TS;
        var v = Velocity; v.X = _walkV.X; v.Z = _walkV.Z;   // steer the walking velocity only; pushes are added for the move below
        var swingStep = Vector3.Zero;   // the swing carrying the body this frame (SwingStep): a push, never kept in _walkV
        if (!IsOnFloor()) v.Y -= _gravity * dt;
        if (!IsOnFloor() && TS["featherFall"] > 0 && !Flying) v.Y = Mathf.Max(v.Y, -Inscriptions.FallCap(TS["featherFall"]));   // the Feather Fall rune on worn armour: a slow fall (Inscriptions.cs)
        BlockMove(dt, ref v);   // the block world: swimming, lava, ice (PlayerBlocks.cs)
        if (_liftT > 0)   // an updraft (Lands.Updraft): rise to its top, then hover there so the player can step off onto the sky island
        {
            _liftT -= dt;
            v.Y = GlobalPosition.Y < _liftTop ? Mathf.MoveToward(v.Y, 15f, 40f * dt) : Mathf.MoveToward(v.Y, (_liftTop + .5f - GlobalPosition.Y) * 2f, 30f * dt);
            _airT = 0f;
        }
        PoiseTick(dt); if (_atkT <= 0 && _swOn) EndSweep();
        _rollCd = Mathf.Max(0, _rollCd - dt); _pdT = Mathf.Max(0, _pdT - dt); _inv = Mathf.Max(0, _inv - dt); _stagger = Mathf.Max(0, _stagger - dt);
        _comboT = Mathf.Max(0, _comboT - dt); _stLockT = Mathf.Max(0, _stLockT - dt);
        SpellChannelWatch(dt);   // a spell channel: the levitation height, and what breaks it (PlayerChannel.cs)

        if (Dead)
        {
            _deadT += dt; v.X = v.Z = 0; Velocity = v; MoveAndSlide();
            _sprWas = false; _sprTired = false; if (Rig != null) Rig.Sprinting = false;   // A-02: nothing of a sprint outlives the hero
            if (_av != null) _av.Play("die", _deathBlend, _av.ClipLength(Avatar.Clip("die")) / Mathf.Max(.1f, _deathRate));   // Death01, each fall a little different (speed, blend: game.death)
            else _model.Rotation = new Vector3(Mathf.Lerp(0, -Mathf.Pi / 2, Mathf.Clamp(_deadT / 0.5f, 0, 1)), _modelYaw, 0);
            if (Downed) DownedTick(dt);   // a party lair: lie here until raised (PlayerDowned.cs)
            else if (_deadT > 3f && !Arenas.Active) Respawner.PlayerDied();
            return;
        }
        // statuses on the hero: damage over time (resisted by type), stuns stagger, slows apply below
        Statuses.Tick(dt, (type, amount, col) =>
        {
            float d = type == "true" ? amount : amount * (1 - Mathf.Clamp(TS["res_" + type], -100, 75) / 100f);
            int n = Mathf.Max(1, Mathf.RoundToInt(d)); Hp -= n; FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.0f, 0), "-" + n, col, 0.7f);
            if (Hp <= 0 && !Dead && !DuelSave()) Die();
        });
        if (Dead) return;
        if (GrabTick(dt)) return;   // in Scarletta's grip: carried, thrown and impaled (PlayerDowned.cs)
        if (CorgiCutTick(dt)) return;   // the corgi's devour cutscene holds the hero (PlayerCorgi.cs, CorgiCutscene.cs)
        if (LairIntro.Active) { v.X = v.Z = 0; Velocity = v; MoveAndSlide(); Animate(dt); return; }   // the boss intro: stand and watch
        if (Statuses.Stunned && !BackstabImmune) _stagger = Mathf.Max(_stagger, .1f);   // the backstab cinematic ignores a stun from before it (only damage over time still ticks)
        if (SkillTick(dt)) { Animate(dt); return; }   // leap or dash in progress
        Underwater.Ensure(this);   // the underwater camera tint, fog and wobble (Water.cs)
        if (BoatRide(dt)) return;   // in a boat: rowing and steering, nothing else (PlayerSwim.cs, F-21)
        CorgiTick(dt);   // corgis (CorgiWorld.cs) and the corgi form (PlayerCorgi.cs)
        if (FormTick(dt, ref v)) return;   // A-16: transformed into an animal or spirit: the form's own movement and abilities (PlayerForm.cs)

        bool captured = Input.MouseMode == Input.MouseModeEnum.Captured || BotKeys;   // BotKeys: a quiet AnimeTool run presses keys by code
        var input = Input.GetVector(Inputs.Left, Inputs.Right, Inputs.Forward, Inputs.Back);
        float camYaw = Rig?.Yaw ?? 0f;
        JumpPressSeen(captured);   // [JUMP] log: a press the jump code below never gets to (PlayerSafeMove.cs)
        var dir = new Vector3(input.X, 0, input.Y).Rotated(Vector3.Up, camYaw);

        // ---- hotkeys
        if (!(BuildMode && BlockWorld.Enabled) && !Instruments.Busy && !CorgiForm) SkillKeys(captured, dt);   // (an instrument in hand: 1-8 play notes, Instruments.cs)   // (build mode: keys 1-9 pick hotbar blocks instead, PlayerBlocks.cs) press casts, or hold to aim (ground spells) / charge (projectiles), release casts
        if (captured && _mRun >= 0 && (Input.IsActionJustPressed(Inputs.Roll) || _holdSlot >= 0)) StopMacro();   // dodging or using a hotbar skill stops a macro
        if (!CorgiForm) MacroKeys(captured, dt);   // Macro 1 / 2: chains of skills (PlayerMacros.cs); the corgi form never fights
        AutoPotions(dt);
        if (captured && Input.IsActionJustPressed(Inputs.PotHp)) UsePotion(true);
        if (captured && Input.IsActionJustPressed(Inputs.PotMp)) UsePotion(false);
        if (captured && !CorgiForm && Input.IsActionJustPressed(Inputs.Mount)) ToggleMount();
        if (captured && !BuildMode && !CorgiForm && Input.IsActionJustPressed(Inputs.ThrowCube)) Cubes.Throw(this);   // Soul Cubes (Cube.cs)
        if (captured && Input.IsActionJustPressed(Inputs.CubeNext)) Cubes.Cycle();
        if (captured && Input.IsActionJustPressed(Inputs.PetStay)) PetWorld.ToggleStay();
        if (captured && Input.IsActionJustPressed(Inputs.View))   // first / third person (CameraRig.FirstPerson), saved in the settings
        {
            Game.Set.FirstPerson = !Game.Set.FirstPerson; Game.SaveSettings();
            Ui.Note(Game.Set.FirstPerson ? (Mounted ? "First person (after you dismount)" : $"First person ({Inputs.KeyOf(Inputs.View)} switches back)")
                : CameraRig.AutoFirstPerson ? "Third person once build mode is put away (Settings > Game: first person while building)" : $"Third person ({Inputs.KeyOf(Inputs.View)} switches back)", new Color(.8f, .85f, 1f));
        }
        ItemPlace.Tick(this, dt, captured);   // holding something to set down, and the placed things around (ItemPlace.cs, PlacedItems.cs)
        if (captured && !ItemPlace.Busy && Input.IsActionJustPressed(Inputs.Realm)) World.TryShiftRealm();   // (while holding, the realm key turns the held thing)
        if (captured && Input.IsActionJustPressed(Inputs.Sneak)) ToggleSneak();   // F-25 (PlayerLife.cs)
        if (captured) ScanInteract(); else { Prompt = ""; InteractFocus.Clear(); }
        BoatPlaceScan(captured);   // a boat in the pack: Interact on open water sets it there (PlayerSwim.cs)
        if (captured && Input.IsActionJustPressed(Inputs.Lock)) { if (Inputs.UsingPad && Targeting.Current != null) Targeting.Clear(); else Targeting.Toggle(Targeting.Current != null); }   // pad: R3 toggles, a right-stick flick switches
        if (captured && Input.IsActionJustPressed(Inputs.Unlock)) Targeting.Clear();
        Targeting.Tick(this);
        // in combat: recently fought, locked on, or a monster nearby is hunting us (checked twice a second)
        _combatT -= dt; _combatScan -= dt; if (Targeting.Current != null) _combatT = Mathf.Max(_combatT, 1f);
        if (_combatScan <= 0)
        {
            _combatScan = .5f;
            foreach (var n in Enemy.All) if (n is Enemy ce && ce.Hunting && !ce.Dead && ce.GlobalPosition.DistanceSquaredTo(GlobalPosition) < 18f * 18f) { _combatT = Mathf.Max(_combatT, 1.5f); break; }
        }
        // hero light: off in daylight, a warm pool of light at night, in the Shadow realm and underground
        float dark = Dungeon.Active ? 1f : Mathf.Clamp((World.Night - .25f) / .5f, 0, 1);
        _glow.LightEnergy = Mathf.Lerp(_glow.LightEnergy, dark * Feel.GlowEnergy, 1f - Mathf.Exp(-3f * dt)); _glow.OmniRange = Feel.GlowRange; _glow.Visible = _glow.LightEnergy > .02f;

        // ---- attack input: tap = light, hold = power (fires on release)
        // attack (left mouse): tap = next step of the chain, hold = keep swinging the chain.
        // heavy (right mouse): pressing starts a short gather; the heavy attack fires by itself when it ends (not on release)
        BlockInput(dt, captured);   // build mode: dig and place instead of attacking (PlayerBlocks.cs)
        if (!_useNear) Fishing.I?.UseScan(this, captured, dt);   // facing water: Interact takes the fishing rod out / puts it away (the pad has no rod button by default)
        bool building = BuildMode && BlockWorld.Enabled || Fishing.Busy || Instruments.Busy || ItemPlace.Busy;   // (holding something to set down: attack places it, ItemPlace.cs) the fishing rod in hand: attack casts and reels (Fishing.cs) instead of swinging
        bool lmb = captured && !building && Input.IsActionPressed(Inputs.Attack);
        // a press during a swing or its recovery waits for them (it used to give up after 0.3 s, so a press early in a slow swing was lost)
        if (BackstabInput(captured && !building, dt) || building) { }   // the held backstab owns the attack key while its prompt shows (PlayerCombatBackstab.cs)
        else if (captured && Input.IsActionJustPressed(Inputs.Attack)) { float rhyLeft = _comboT - Tune.F("player.chainWindow", 1.3f); _pressPerfect = _comboT > 0 && rhyLeft <= _stepTotal * Feel.ComboF("perfectWindow", .25f) && rhyLeft > -.2f; if (!TryAttack(false)) { _hasQueue = true; _queuePower = false; _queueT = QueueWait(); } }
        else if (lmb && !_hasQueue && _atkT <= 0 && _heavyT <= 0) TryAttack(false);   // held: the chain on repeat
        // pressing heavy drops a buffered light press, so the light swing cannot start during the gather and take the heavy's turn
        if (captured && !building && Input.IsActionJustPressed(Inputs.Heavy) && _heavyT <= 0 && !Dead) { _heavyT = HeavyGather; _heavyFresh = true; if (!_queuePower) _hasQueue = false; FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.1f, 0), "Heavy", new Color(1f, .8f, .45f), .35f); }
        if (_heavyT > 0) { _heavyT -= dt; if (_heavyT <= 0 && !TryAttack(true)) { _hasQueue = true; _queuePower = true; _queueT = QueueWait(); } }
        if (_hasQueue && _heavyT > 0 && !_queuePower) _hasQueue = false;   // no light swing while a heavy gathers
        if (_hasQueue) { _queueT -= dt; if (_queueT <= 0) _hasQueue = false; else if (_atkT <= 0 && TryAttack(_queuePower)) _hasQueue = false; }

        // ---- block
        bool wantBlock = captured && GuardOk && !CorgiForm &&Input.IsActionPressed(Inputs.Guard) && _atkT <= 0 && _rollT <= 0 && _stagger <= 0 && _castT <= 0 && St > 0 && !Mounted;
        GuardSpamTick(captured, dt);
        if (wantBlock && !_blocking) { _blockT = 0; _parryWin = SpamParryWindow(); }
        _blocking = wantBlock;
        if (_riposteT > 0) _riposteT -= dt;
        if (_blocking) { _blockT += dt; _modelYaw = camYaw; }

        // ---- attack + cast timelines
        // recovery: once a swing ends (or is cut short by moving), the next one waits; heavier swings and finishers wait longer
        if (_recT > 0) _recT -= dt;
        if (_atkT <= 0) _offSwing = false;   // A-12: between swings the hero's weapon is the main hand's again
        if (_atkT <= 0 && _recPending > 0) { _recT = _recDur = _recPending; _recPending = 0; _recClip = _step?.Rec ?? ""; }
        if (_atkT > 0)
        {
            if (!AerialHold(dt, ref v)) { _atkT -= dt * (_hpT > 0 ? _hpMul : 1f); if (_hpT > 0) _hpT -= dt; }   // the hit pause holds the swing with the model; an aerial attack's plunge holds it until the landing (PlayerCombat.cs)
            float prog = 1f - _atkT / _atkDur; var a = _atk ?? W.Combo[0];
            if (_atkSkill == null && !Ranged)
            {   // melee: the blade's hitbox is live through the active window (PlayerCombat.cs)
                ActiveWindow(a, out float s0, out float s1);
                if (!_swOn && !_hitDone && prog >= s0) { _hitDone = true; BeginSweep(a); }
                else if (_swOn) { if (prog > s1 || _atkT <= 0) EndSweep(); else SweepTick(); }
            }
            else if (!_hitDone && prog >= a.Hit) { _hitDone = true; if (_atkSkill != null) { CastWentOff(); FireWeaponSkill(_atkSkill); } else FireWeapon(); }
            if (_atkT <= 0) EndSweep();
            if (Ranged) _modelYaw = Targeting.Aim is Enemy at ? Util.YawTo(at.GlobalPosition.X - GlobalPosition.X, at.GlobalPosition.Z - GlobalPosition.Z) : camYaw;
            else
            {
                // lunge forward between wind-up and impact; spinning attacks turn the whole body
                if (a.Lunge > 0 && prog > a.Wind && prog < a.Hit) { var fw = new Vector3(-Mathf.Sin(_spinBase), 0, -Mathf.Cos(_spinBase)); float span = Mathf.Max(.05f, (a.Hit - a.Wind) * _atkDur); _kb += fw * (a.Lunge / span) * dt * 3.3f; }
                if (a.Spin != 0 && prog > a.Wind) { float q = Mathf.Clamp((prog - a.Wind) / (1 - a.Wind) * 1.4f, 0, 1); _modelYaw = _spinBase + Mathf.DegToRad(a.Spin) * (q * q * (3 - 2 * q)); }
            }
        }
        if (_castT > 0)
        {
            _castT -= dt; _modelYaw = camYaw;
            if (!_fired && _castT <= 0 && _castSkill != null) { _fired = true; var cs = _castSkill; _castSkill = null; CastWentOff(); Execute(cs); }
        }

        // ---- movement
        float moveMul = 1f + TS["move"] / 100f;
        if (_bsT > 0) BackstepTick(dt, ref v);   // the backstep: a short hop back (PlayerCombat.cs)
        else if (_rollT > 0)
        {
            _rollT -= dt; _rollEl += dt; float rs = RollSpeedNow(dt); v.X = _rollDir.X * rs; v.Z = _rollDir.Z * rs;   // i-frames only inside roll.iStart..iEnd (IFrames)
            _rollTrailT -= dt; if (_rollTrailT <= 0 && _rollT > 0) { _rollTrailT = RollTime * .35f; Fx.RollPuff(GlobalPosition, _rollPd); }   // smoke trail along the i-frame window
            if (_rollT <= 0) { Fx.Dust(GlobalPosition, .4f); Rig?.Shake(.025f); }   // roll end: small puff + tiny camera settle
        }
        else
        {
            // Golden Wings: Jump in the air takes off; landing, tiring out or taking the wings off ends the flight
            if (Flying && ((IsOnFloor() && !(captured && Input.IsActionPressed(Inputs.Jump))) || !FlightOk || _stagger > 0)) Flying = false;   // (FlightOk: the wings on foot, a flying mount when riding; PlayerMount.cs)
            else if (!Flying && captured && Input.IsActionJustPressed(Inputs.Jump) && !IsOnFloor() && _airT > .12f && FlightOk && (Mounted ? MountSt > 3f : St > 5f)) { Flying = true; Sfx.Play("swing", .6f); }
            if (SpellChannelMove(dir, moveMul, dt, ref v)) { }   // channelling a spell: rooted or gliding, levitating (PlayerChannel.cs)
            else if (ChannelTick(dt, dir, captured)) { v.X = Mathf.MoveToward(v.X, 0, Accel * dt); v.Z = Mathf.MoveToward(v.Z, 0, Accel * dt); }   // channelling: feet planted
            else if (Flying) FlyMove(dir, moveMul, captured, dt, ref v);
            else {
            // dodge: commits like a swing (a swing can only be rolled out of after its active window); any stamina left allows it.
            // By direction against the view / locked foe: forward = roll, left / right = side step, back or none = back hop (PlayerCombat.TryHop)
            if (RollWanted(captured) && IsOnFloor() && _rollCd <= 0 && (_atkT <= 0 || RollCancelOk()) && _stagger <= 0 && St >= Tune.F("stamina.minToAct", 1f) && !Mounted)   // (A-14: Agility lowers the roll's cost)
            {
              RollBufClear(); if (_atkT > 0) { _atkT = 0; EndSweep(); }
              if (TryHop(dir, camYaw)) _bsFresh = true;
              else
              {
                _rollDir = dir.LengthSquared() > 0.01f ? dir.Normalized() : new Vector3(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw));
                _rollT = RollTime; _rollEl = 0; _rmPrev = 0; _rollCd = 0.6f; _recT = 0; _recPending = 0; UseStamina(Tune.F("stamina.roll", 14) * RollCostMul);
                _rollPd = false; _rollFrom = GlobalPosition; _rollTrailT = RollTime * .3f;   // roll start: dust kick behind, cloth whoosh, first smoke puff
                Fx.Dust(GlobalPosition - _rollDir * .6f, .4f); Sfx.Play("swing", .8f); Fx.RollPuff(GlobalPosition, false);
                _modelYaw = Util.YawTo(_rollDir.X, _rollDir.Z);   // face the roll (a roll also cancels the recovery, above); this line was lost in a comment since 217a461
              }
            }
            // jump: a press is kept for game.move.jumpBuffer (0.15 s) and works within game.move.coyote (0.12 s) of leaving the floor or while
            // perched on an edge (the capsule resting on a block corner is "not on the floor"): a press during a one-frame floor flicker
            // or on an edge used to do nothing (autoplay jump_failed "rose 0.00 m", 2026-12-06; PlayerSafeMove.cs)
            // (the press is also seen as an edge of the held state, physics frame to physics frame: a press stamped between two physics
            // frames could miss "just pressed" here; autoplay round 4 jump_failed again)
            bool jumpDown = captured && Input.IsActionPressed(Inputs.Jump), jumpEdge = jumpDown && !_jumpWasDown; _jumpWasDown = jumpDown;
            if (captured && Input.IsActionJustPressed(Inputs.Jump) || jumpEdge || DevJump) _jumpBuf = Tune.F("move.jumpBuffer", .15f);
            if (_jumpBuf > 0 && JumpGround() && _atkT <= 0 && _stagger <= 0) { _jumpBuf = 0; v.Y = JumpVelocity * JumpMul * MountJumpMul; LifeJumped(); JumpFired(); }   // F-25: jumping levels jump higher
            else if (_jumpBuf > 0) JumpHeld(_atkT > 0 ? "attacking" : _stagger > 0 ? "staggered" : NoGroundWhy());
            DevJump = false;

            // A-02: sprint = the sprint input held right now, in play (mouse captured), moving, not doing anything else, and not out of breath.
            // (The old Input.ActionRelease here cleared nothing: since Godot 4.3 it only undoes Input.ActionPress, not a held key or pad press.
            // Inputs.ForceRelease sends the real release events; Inputs.ReleaseStuckKeys catches a key-up Windows never delivered.)
            if (!captured) Inputs.ForceRelease(Inputs.Sprint);   // a menu took the keyboard: the key has to be pressed again afterwards
            bool sprintHeld = captured && Input.IsActionPressed(Inputs.Sprint);
            if (_sprTired && St >= Mathf.Min(Tune.F("stamina.sprintResume", 25f), D.MaxSt() * .5f)) _sprTired = false;   // got the breath back
            bool sprint = sprintHeld && !_sprTired && St > 1f && dir.LengthSquared() > 0.01f && _atkT <= 0 && _castT <= 0 && _stagger <= 0 && !_blocking && !Mounted && !Sneaking;
            if (sprintHeld && !_sprTired && St <= 1f) { _sprTired = true; sprint = false; }   // empty bar: drop to a jog and let it refill
            _sprinting = sprint;
            float speed = (sprint ? SprintSpeed : RunSpeed) * moveMul;   // matched to the clips' own stride (Avatar gait speeds)
            if (Sneaking && !Mounted) speed *= SneakSpeedMul;   // F-25: sneaking is slow (faster with sneaking levels)
            if (Mounted) speed = MountMove(sprintHeld, dir.LengthSquared() > .01f, dt) * moveMul * (1 + StatPipeline.Key("rideP") / 100f);   // F-25: riding levels
            if (_atkT > 0 && !Ranged && _atk != null)
            {
                // melee: feet planted until the blow lands (lunges move the body themselves); after it, moving cancels the recovery
                speed = 0;   // committed: the swing plays out (moving no longer cancels it; only a roll does, after the active window)
            }
            else if (_atkT > 0 || _castT > 0) speed *= 0.3f;
            if (_blocking) speed *= 0.5f;
            if (_backpedal) speed *= 0.75f;   // backing away from a locked foe is slower
            speed *= Statuses.SpeedMul * _fluidSpeed;   // swimming and wading in lava are slower
            if (_spinLeft > 0) speed = Mathf.Max(speed, 3.5f);
            if (_stagger > 0) speed = 0;
            if (sprint) { St = Mathf.Max(0, St - Feel.SprintDrain * SprintCostMul * dt); _stLockT = Mathf.Max(_stLockT, Feel.SprintRegenDelay); }   // data/feel.json "move"
            {   // sprint feel: camera FOV/bob flag, start dust + whoosh, 0.15 s skid with a puff when stopping from full speed
                float hs = new Vector2(v.X, v.Z).Length(); bool fast = sprint && hs > SprintSpeed * .7f && IsOnFloor();
                if (Rig != null) Rig.Sprinting = fast;
                if (sprint && !_sprWas && IsOnFloor()) { Fx.Dust(GlobalPosition, .5f); Sfx.Play("swing"); }
                else if (!sprint && _sprWas && hs > SprintSpeed * .8f && IsOnFloor() && !Mounted) { _skidT = .15f; Fx.Dust(GlobalPosition, .4f); }
                _sprWas = sprint; _skidT = Mathf.Max(0, _skidT - dt);
            }
            // weight: speeding up and slowing down take a moment (data/tuning.json game.move.accel / decel), ice slower still
            var target = dir * speed; bool faster = target.LengthSquared() > v.X * v.X + v.Z * v.Z;
            float a = (IsOnFloor() ? (faster ? Tune.F("move.accel", Accel) : Tune.F("move.decel", Accel)) : AirAccel) * dt * _accelMul * (_skidT > 0 ? .35f : 1f);
            v.X = Mathf.MoveToward(v.X, target.X, a); v.Z = Mathf.MoveToward(v.Z, target.Z, a);
            if (_atkT > 0 && !Ranged && _atk != null)
            {   // melee step-in on the chosen foe overrides the planted feet; otherwise the swing carries the body forward (root motion / step curve)
                float pr = 1f - _atkT / _atkDur;
                var stp = SwingStep(pr, dt);   // always advanced: skipped during the step-in, the whole unused step landed in one frame at the impact (0.6 m in 1/60 s)
                if (!Magnet(pr, dt, ref v) && _atkSkill == null) swingStep = stp;   // added after _walkV is kept (below): stored in it, the step piled up every frame (a 0.4 m step became 7 m at 16 m/s)
            }
            }
        }
        // pushes (lunges, blows) ride on top of the walking velocity; take last frame's push off first, or it piles up every frame
        _kb = _kb.MoveToward(Vector3.Zero, 25f * dt);
        _hitKb = _hitKb.MoveToward(Vector3.Zero, 12f * dt);   // being struck: about 0.5 m for a normal blow
        _walkV = new Vector3(v.X, 0, v.Z);
        var push = _kb * .3f + _hitKb + swingStep; v.X += push.X; v.Z += push.Z;

        // ---- regeneration
        RegenTick(dt, _stLockT <= 0 && !_blocking && _atkT <= 0, StatPipeline.Key("stRegenP"));   // natural (race, costs food) + bonus (gear, passives, buffs): PlayerRegen.cs

        // ---- facing
        var flat = new Vector3(v.X, 0, v.Z);
        _backpedal = false;
        if (Targeting.Current is Enemy lk && IsInstanceValid(lk) && _atkT <= 0 && _rollT <= 0 && _bsT <= 0 && !Mounted)   // (a side step / back hop keeps its own facing: BackstepTick)
        {
            // moving around a locked foe. The clips only run forward, so: sideways = turn into the step (keeping an eye on the foe),
            // backwards = keep facing the foe and play the run in reverse (backpedal)
            // lock-on strafing: the hips and legs turn into the step (up to lock.legMax), the torso and head twist back to the foe (HeroPose)
            var td = lk.GlobalPosition - GlobalPosition; float ty = Util.YawTo(td.X, td.Z), want = ty;
            if (flat.LengthSquared() > .5f)
            {
                float my = Util.YawTo(flat.X, flat.Z), sd = Util.AngDiff(ty, my), diff = Mathf.Abs(sd);
                float legMax = Mathf.DegToRad(Tune.F("lock.legMax", 75f));
                if (diff >= Mathf.DegToRad(Tune.F("lock.backpedalFrom", 120f))) _backpedal = true;
                else want = ty + Mathf.Clamp(sd, -legMax, legMax);
            }
            _modelYaw = Mathf.LerpAngle(_modelYaw, want, 1f - Mathf.Exp(-12f * dt));
            _torsoYaw = Util.AngDiff(_modelYaw, ty) * Tune.F("lock.torsoShare", .9f);
        }
        else if (_atkT <= 0 && !_blocking && _rollT <= 0 && _bsT <= 0 && _castT <= 0 && !_chOn && flat.LengthSquared() > 0.5f)   // (a spell channel faces its aim: PlayerChannel.cs)
            _modelYaw = Mathf.LerpAngle(_modelYaw, Util.YawTo(flat.X, flat.Z), 1f - Mathf.Exp(-14f * dt));
        // first person: the body always faces the view (mouse look turns the hero directly), so the head stays behind the camera
        if (Rig != null && Rig.FirstPerson) { _modelYaw = camYaw; _spinBase = camYaw; }
        BlockSwingFacing();   // A-01: while the pickaxe swings the hero stays turned to the block under the reticle (PlayerBlocks.cs)

        float stepY0 = GlobalPosition.Y; bool stepFloor0 = IsOnFloor();
        Velocity = v; MoveAndSlide();
        BlockFloorGuard(stepY0);   // sank into blocks whose collision is being rebuilt (a dig's re-mesh): held on top (PlayerSafeMove.cs)
        float movedY = GlobalPosition.Y;
        PerchTick(dt, stepY0);   // resting on an edge without "floor" (jumps still work from there), the jump buffer (PlayerSafeMove.cs)
        UnstickTick(dt);   // wedged inside a wall or the ground: lifted out to the nearest free spot (PlayerSafeMove.cs)
        VoidTick(dt);   // buried in blocks: onto the top; falling into the void: back to the last safe spot (PlayerSafeMove.cs)
        JumpWatch(dt, movedY);   // [JUMP] log: why a press did nothing, what stopped a jump (PlayerSafeMove.cs)
        StepDown(stepY0, stepFloor0);   // a block walked off: the model eases down with the floor snap (PlayerBlocks.cs)
        LifeLayer(dt);   // lean, head, arms, lock-on twist, melee bend (HeroPose, PlayerCombat.cs)
        LifeTick(dt);   // F-25: walking, running, swimming, sneaking, creeping, climbing, riding and jumping XP from real movement (PlayerLife.cs)
        Animate(dt);
        Game.PlayTime += dt;
    }

    // ------------------------------------------------------------------ animation (procedural, on the HeroRig joints)
    float _peakY;
    void Animate(float dt)
    {
        Feel.Load(); var w = W;
        // ---- locomotion: stride phase advances with ground speed, so feet roughly match the distance covered
        float hv = new Vector2(Velocity.X, Velocity.Z).Length();
        // grounded for animation: a moment in the air over a bump is not a fall (coyote time); a jump is
        _airT = IsOnFloor() ? 0 : _airT + dt; bool floor = IsOnFloor() || (_airT < .2f && Velocity.Y < 1f);
        if (_feet != null) _feet.Enabled = floor && !Mounted && _chLift < .01f;   // (levitating: no feet planted on the ground below)
        if (!floor) _peakY = Mathf.Max(_peakY, GlobalPosition.Y);
        if (floor && !_wasFloor)
        {
            _landT = .22f; float fall = _peakY - GlobalPosition.Y;
            if (fall > 1.2f && !Mounted && _liftT <= 0)
            {
                float k = Mathf.Clamp((fall - 1.2f) / 6f, 0, 1);
                Fx.Dust(GlobalPosition, .5f + k * 1.1f); Rig?.Shake(.03f + k * .1f);
                if (Feel.LandSound && fall >= Feel.LandMinFall) Sfx.Play("land_thud", .6f + k * .6f, 1f - k * .2f);   // feel.json sound: jumps land silently, only real drops thud
                _landT = .3f;
            }
        }
        if (floor) _peakY = GlobalPosition.Y;
        _wasFloor = floor; _landT = Mathf.Max(0, _landT - dt);
        float moveAmt = floor && !Mounted && _rollT <= 0 ? Mathf.Clamp(hv / SprintSpeed, 0, 1) : 0f;
        _walkAmt = Mathf.Lerp(_walkAmt, moveAmt, 1f - Mathf.Exp(-10f * dt));
        _walkPh = Mathf.Wrap(_walkPh + hv * Feel.Stride * dt, 0, Mathf.Tau); _idleT += dt;
        float s = Mathf.Sin(_walkPh), amt = _walkAmt;
        bool atk = _atkT > 0 && _atk != null; float prog = atk ? 1f - _atkT / _atkDur : 0f;
        // crouch: wind-ups load the legs, landings absorb the fall
        float crouch = _landT / .22f * .8f + (atk && !w.Ranged ? Mathf.Sin(Mathf.Clamp(prog / Mathf.Max(.05f, _atk!.Hit), 0, 1) * Mathf.Pi) * (_atkPower ? .55f : .3f) : 0f) + (_blocking ? .25f : 0f);
        var legs = new HeroRig.LegPose
        {
            SwingR = s * Feel.LegSwing * amt + crouch * .35f, SwingL = -s * Feel.LegSwing * amt - crouch * .1f,
            KneeR = Mathf.Max(0, Mathf.Sin(_walkPh + 1.3f)) * 1.1f * amt + .06f + crouch * .7f, KneeL = Mathf.Max(0, Mathf.Sin(_walkPh + 1.3f + Mathf.Pi)) * 1.1f * amt + .06f + crouch * .45f,
        };
        if (Mounted || InBoat != null) { legs.SwingR = legs.SwingL = 1.2f; legs.KneeR = legs.KneeL = 1.4f; legs.Splay = .35f; }
        else if (!floor && _rollT <= 0) { legs.SwingR = .7f; legs.KneeR = 1.3f; legs.SwingL = -.15f; legs.KneeL = .5f; }
        else if (_rollT > 0) { legs.SwingR = legs.SwingL = 1.4f; legs.KneeR = legs.KneeL = 2f; }
        float bob = Mathf.Abs(Mathf.Cos(_walkPh)) * Feel.Bob * amt - Feel.Bob * 0.5f * amt;     // two bounces per stride
        float breath = Mathf.Sin(_idleT * 2.2f) * Feel.Breath * (1f - amt);                      // idle breathing
        float lean = Feel.Lean * amt * amt;                                                       // forward lean grows with speed
        float roll = _rollT > 0 ? (1f - _rollT / RollTime) * Mathf.Tau : 0f;
        if (_av != null) { roll = 0; bob = breath = crouch = 0; }   // the model's clips do the roll, bob and crouch
        float tilt = SwimTilt(dt, hv);   // swimming along: the body lies forward about the hips (PlayerSwim.cs)
        _model.Rotation = new Vector3(roll - tilt * 1.3f, _modelYaw, 0);
        _stepEase.Tick(dt);   // a block step: the model eases up (or down) over game.move.stepTime instead of popping (PlayerBlocks.StepUp)
        if (_av != null && PoseLayer() is { } spl) spl.StepDip = Mounted || Flying || Swimming ? 0f : _stepEase.Dip * Tune.F("move.stepDip", .45f);   // the knees and hips flex over the rise (HeroPose)
        var swimOff = Vector3.Zero;
        if (tilt > .001f) { var piv = new Vector3(0, 1.05f, 0); swimOff = piv - Basis.FromEuler(_model.Rotation) * piv; }
        _model.Position = new Vector3(0, (Mounted ? _mountY : 0f) + bob + breath - crouch * .12f - StepLift + _chLift, 0) + swimOff;   // _chLift: levitating while channelling (PlayerChannel.cs)
        MountAnimate();   // the mount turns with us, its gait follows our speed (PlayerMount.cs)

        // ---- hands
        var restR = w.Rest; var lift = new Vector3(0, breath * .6f, 0);
        bool free = !atk && _castT <= 0 && !_blocking && !Mounted;
        float armSwing = free ? s * Feel.ArmSwing * amt * .3f : 0f;
        restR.H += new Vector3(0, 0, armSwing) + lift;
        var r = restR; float twist = -s * .12f * amt, spineLean = lean * .6f;
        var restL = new HandPose { H = new Vector3(-.42f, .97f, -.12f) + new Vector3(0, 0, -armSwing) + lift, Yaw = 0, Pitch = -60 };
        HandPose l = restL;
        if (atk && !w.Ranged)
        {
            r = AttackPose(_atk!, restR, prog);
            twist = Mathf.Clamp(Mathf.DegToRad(r.Yaw) * .4f, -.7f, .7f);                     // the chest turns into the swing
            spineLean = lean * .6f + Mathf.Clamp(-(r.H.Y - 1.3f) * .5f, -.15f, .35f);          // and folds over low strikes
            l = new HandPose { H = new Vector3(-.38f, 1.05f, -.25f) - new Vector3(twist * .3f, 0, 0), Yaw = 0, Pitch = -40 };
        }
        else if (atk && w.Ranged)
        {
            float a = Mathf.Clamp(prog / Mathf.Max(.05f, _atk!.Hit), 0, 1); float e = a * a * (3 - 2 * a);
            if (w.LeftHand) // bow: left arm extends the bow, right hand draws to the cheek, then releases
            {
                l = HandPose.Lerp(new HandPose { H = new Vector3(-.4f, 1.05f, -.2f), Yaw = 0, Pitch = 40 }, w.Aim, Mathf.Min(1, e * 1.6f));
                r = prog < _atk!.Hit ? HandPose.Lerp(w.Aim, w.Draw, e) : HandPose.Lerp(w.Draw, w.Aim, Mathf.Clamp((prog - _atk.Hit) * 6, 0, 1));
                r.H.X = Mathf.Max(r.H.X, .05f); twist = -.25f;
            }
            else { r = HandPose.Lerp(restR, w.Aim, prog < _atk!.Hit ? e : 1f - Mathf.Clamp((prog - _atk.Hit) * 2.5f, 0, 1)); twist = .15f; }
        }
        else if (_castT > 0)
        {
            float p = 1f - _castT / Mathf.Max(0.05f, _castDur), e = p * p * (3 - 2 * p);
            r = HandPose.Lerp(restR, w.Ranged ? w.Aim : new HandPose { H = new Vector3(.3f, 1.55f, -.45f), Yaw = 0, Pitch = 60 }, e);
            l = HandPose.Lerp(restL, new HandPose { H = new Vector3(-.2f, 1.45f, -.52f), Yaw = -20, Pitch = 10 }, e);
            spineLean = -.1f * e;
        }
        if (_blocking) l = new HandPose { H = new Vector3(-.12f, 1.3f, -.46f), Yaw = -90, Pitch = 0 };
        // two-handed weapons: the off hand holds the grip (behind the main hand, or ahead of it on a spear or staff shaft)
        if (w.Hands > 1 && !w.LeftHand) l = new HandPose { H = r.H - r.Dir * w.Grip, Yaw = r.Yaw, Pitch = r.Pitch };
        if (w.LeftHand && !atk) { l = new HandPose { H = new Vector3(-.4f, 1.0f, -.18f) + new Vector3(0, 0, -armSwing), Yaw = 0, Pitch = -65 }; r = new HandPose { H = r.H, Yaw = -6, Pitch = -60 }; }
        _rig.SteadyLeft = HasShield || w.LeftHand;
        Vector3? look = Targeting.Current != null && IsInstanceValid(Targeting.Current) ? _rig.ToLocal(Targeting.Current.GlobalPosition + Vector3.Up * 1.2f) : null;
        _rig.Pose(dt, legs, twist, spineLean, r, l, look);
        _nLegs = legs; _nTwist = twist; _nLean = spineLean; _nR = r; _nL = l;   // sent to friends in multiplayer

        // cape streams back with speed and flutters
        _capeX = Mathf.Lerp(_capeX, -(.05f + amt * .75f + Mathf.Sin(_idleT * 7f) * .05f * amt + (_rollT > 0 ? .4f : 0) + (!floor ? .5f : 0)), 1f - Mathf.Exp(-6f * dt));
        _rig.Cape.Rotation = new Vector3(_capeX + spineLean, 0, 0);
        if (_av?.Cape != null) _av.PoseOldCape(-_capeX * .8f, dt);   // the model's back is +Z of the old rig's; limited and pushed out behind the legs (AvatarCape.cs)
        // swing trail during the cutting part of a melee attack: weapon colour, gold for power attacks, hot orange for finishers
        if (atk && !w.Ranged && w.Id != "unarmed")   // fists leave no swing trail
        {
            _trail.Emit = prog > _atk!.Wind * .9f && prog < Mathf.Min(.95f, _atk.Hit + .3f);
            int ts = _atkPower ? 0 : Mathf.Max(0, _combo);
            _trail.Col = (_atkPower ? new Color(1f, .8f, .35f) : _atk.Finisher ? w.Trail.Lerp(new Color(1f, .82f, .4f), Feel.ComboF("finisherGold", .7f)) : w.Trail.Lerp(Colors.White, ts * Feel.ComboF("trailBrightStep", .1f)));
            _trail.Life = .22f * (1f + ts * Feel.ComboF("trailLifeStep", .12f));
        }
        else _trail.Emit = false;
        AnimateAvatar(hv, floor, atk);
    }

    /// <summary>Picks the model's clip from the hero's state (data/avatar.json "clips"). Attacks and casts are stretched to their real duration.</summary>
    void AnimateAvatar(float hv, bool floor, bool atk)
    {
        var a = _av; if (a == null) return; var w = W;
        a.FlapWings(Game.PlayTime, Flying);   // Golden Wings beat in flight, fold at rest
        if (Channeling) { a.Play("channel", .2f); return; }
        if (SpellChannelAnim(a, hv)) return;   // channelling a spell: "levitate" once risen (PlayerChannel.cs)
        bool rolling = _rollT > 0; bool rollStart = rolling && !_avRolling; _avRolling = rolling;
        if (Mounted || InBoat != null) { a.Play("sit"); return; }
        if (Swimming && !rolling && !atk && _castT <= 0) { a.Play("idle", .25f); a.SwimPose(_swimPh, _swimTilt); return; }   // breaststroke / treading water (AvatarSwim.cs)
        if (_bsT > 0)
        {   // the side step / back hop: the crouch HeroPose.HopPose builds them on; without it the old hop-back clip (data/avatar.json attackAnims.backstep)
            // over the idle, not the crouch: on the chibi body Crouch_Idle sinks the hips to half height, a squat rather than a step
            if (a.HasClip("rollBase")) a.Play(Tune.F("anim.hopOverCrouch", 0) > .5f ? "rollBase" : "idle", Avatar.Blend("toRoll", .08f));
            else if (_bsSide == 0) a.Play(Avatar.AtkName("backstep"), Avatar.Blend("toRoll", .08f), _bsDur, _bsFresh);
            else a.Play("idle", Avatar.Blend("toRoll", .08f));
            _bsFresh = false; return;
        }
        // the roll: a crouch the tucked roll is built on (HeroPose.TuckRoll); the dive-roll clips only where that clip is missing
        if (rolling) { a.Play(a.HasClip("rollBase") ? "rollBase" : a.HasClip("rollRM") ? "rollRM" : "roll", Avatar.Blend("toRoll", .08f), a.HasClip("rollBase") ? 0 : RollTime, rollStart); return; }
        if (_stagger <= 0) _gettingUp = false;
        if (_stagger > 0 && _hurtKind == "hitHeavy" && a.HasClip("getUp") && _stagger <= Tune.F("poise.getUp", .9f))
        {   // knocked down (Hit_Knockback ends lying flat): get up instead of popping straight to standing; untouchable while rising
            if (!_gettingUp) { _gettingUp = true; _inv = Mathf.Max(_inv, _stagger); }
            a.Play("getUp", .2f, _stagger + .1f); return;
        }
        if (_stagger > 0) { bool fresh = _hurtSerial != _avHurt; _avHurt = _hurtSerial; a.Play(a.HasClip(_hurtKind) ? _hurtKind : "hit", Avatar.Blend("toHit", .06f), 0, fresh); return; }   // every blow restarts the flinch: Hit_Chest / Hit_Head / Hit_Knockback / Idle_Shield_Break
        if (BuildSwing(a)) return;   // build mode: the pickaxe swing (PlayerBlocks.cs)
        // the heavy press gathers (HeavyGather) before the swing: its wind-up starts now, so the body coils instead of standing still
        if (_heavyT > 0 && !atk && !w.Ranged && Attacks.PowerAnimOf(w.Id) is { Length: > 0 } pa0 && AtkAnim(pa0) is { } pa && a.PlayAttack(pa, _heavyT + Tune.F("attack.heavyPreHit", .45f), _heavyFresh)) { _heavyFresh = false; _preHeavy = pa; return; }
        if (!atk && _heavyT <= 0) _preHeavy = "";
        // the bow at the ready between shots: raised, an arrow nocked and a little drawn, the legs on their own clip; it lowers (AvatarBow)
        // once weaponAnims.bow.ready seconds pass without a shot
        if (!atk && Game.PlayTime < _bowReadyUntil && floor && Avatar.WeaponAnim(w.Id) is { } rbw && Avatar.Str(rbw, "pose") == "bow" && !Sprinting)
        {
            a.BowPose(JsonUtil.F(rbw, "readyDraw", .3f), 0f, BowAim(), "hold");
            a.Move(hv, floor, false, false, _backpedal, false); return;
        }
        if (atk)
        {
            bool fresh = _atkSerial != _avAtk; _avAtk = _atkSerial;
            var wa = Avatar.WeaponAnim(w.Id);   // data/avatar.json "weaponAnims": how this weapon type's attack is animated
            if (wa is { } bw && Avatar.Str(bw, "pose") == "bow" && _atk != null)
            {
                // bow (procedural, scripts/AvatarBow.cs): raise, draw to the cheek through the wind-up, hold, release at the shot, then lower
                float t = (1f - _atkT / Mathf.Max(.01f, _atkDur)) * _atkDur, tHit = _atk.Hit * _atkDur;
                if (fresh) _bowFromReady = Game.PlayTime < _bowReadyUntil;   // the bow is already up with an arrow nocked: no raise, the draw starts at once
                float r0 = _bowFromReady ? JsonUtil.F(bw, "readyDraw", .3f) : 0f;
                float ds = _bowFromReady ? 0f : Mathf.Min(JsonUtil.F(bw, "raise", .2f) * .6f, tHit * .4f), de = Mathf.Max(ds + .02f, tHit * JsonUtil.F(bw, "drawEnd", .88f));
                float u = Mathf.Clamp((t - ds) / (de - ds), 0, 1); u = u * u * (3 - 2 * u); u = r0 + (1f - r0) * u;
                bool released = t >= tHit;
                if (!released || t < tHit + JsonUtil.F(bw, "hold", .12f))
                    a.BowPose(released ? 1f : u, released ? 1f : 0f, BowAim(), released ? "release" : t < ds ? "raise" : u < 1f ? "draw" : "hold");
                else
                {   // after the follow-through the string hand nocks the next arrow and the bow stays up, ready (weaponAnims.bow.ready s)
                    float n = Mathf.Clamp((t - tHit - JsonUtil.F(bw, "hold", .12f)) / .15f, 0, 1);
                    a.BowPose(JsonUtil.F(bw, "readyDraw", .3f) * n, 0f, BowAim(), "hold");
                }
                _bowReadyUntil = Game.PlayTime + JsonUtil.F(bw, "ready", 1.4f);
                a.Move(hv, floor, false, false, _backpedal, false);   // the legs keep their own clip under the arms
                return;
            }
            // the step's own animation (data/attacks.json "anim"), timed so its blow lands when the damage does; else the old clips
            if (_step != null && _step.Anim != "" && _atk != null)
            {   // once the swing's follow-through has played, its recovery clip carries on to the end (no held last frame, no snap)
                string an = AtkAnim(_step.Anim); bool th = an != _step.Anim;   // two-handed style: the authored TH_ clip, which carries its own follow-through (no one-handed recovery clip after it)
                if (!fresh && a.Cur.StartsWith("atk_rec")) return;
                if (!fresh && a.Cur == Avatar.AtkName(an) && a.AttackDone && _step.Rec != "" && !th) { a.PlayRecovery(_step.Rec, _atkT + _recPending); return; }
                float follow = (1f - _atk.Hit) * _atkDur + _recPending * Tune.F("anim.followRecShare", 1f);   // the follow-through ends with the recovery (no slow-motion hang)
                if (fresh && _atkPower && _preHeavy == an && a.Cur == Avatar.AtkName(an) && !a.AttackDone) { _preHeavy = ""; a.RetimeAttack(_atk.Hit * _atkDur, follow); return; }   // the gathered wind-up carries on into the swing
                if (a.PlayAttack(an, _atk.Hit * _atkDur, fresh, -1f, 0f, follow)) return;
            }
            string shootKey = wa is { } sw && Avatar.Str(sw, "shoot") != "" ? Avatar.Str(sw, "shoot") : w.LeftHand ? "shoot" : "cast";
            string key = w.Ranged ? shootKey : _atkPower ? (w.Hands > 1 ? "powerHeavy" : "power") : w.Hands > 1 ? "heavy" : "melee";
            a.Play(key, .06f, _atkDur, fresh, _step != null ? _step.AnimStep : Mathf.Max(0, _combo - 1)); return;
        }
        // the follow-through of a heavy swing or finisher, while standing (moving hands the legs back at once)
        if (_recT > 0 && _recDur > Tune.F("attack.recClipMin", .4f) && _recClip != "" && !TwoHandStyle && hv < .8f && floor) { a.PlayRecovery(_recClip, _recT + .15f); return; }
        if (_castT > 0) { bool fresh = _castSerial != _avCast; _avCast = _castSerial; a.Play("cast", Avatar.Blend("toCast", .12f), _castDur, fresh); return; }
        if (_blocking)
        {   // Sword_Block is a one-shot that stands back up after ~0.7 s: hold its guard while the key is held; a blocked blow knocks it back a little
            a.Play("block", Avatar.Blend("toBlock", .15f));
            if (_blockHitSerial != _avBlockHit) { _avBlockHit = _blockHitSerial; a.Recoil("block", Tune.F("anim.blockRecoilAt", .12f)); }
            a.HoldAt("block", Tune.F("anim.blockHoldAt", .3f)); return;
        }
        // let a finished swing play out only while standing still; once the hero moves, the legs take over at once (no sliding)
        if (hv < .8f && a.Busy && floor && (a.Cur.Contains("Sword") || a.Cur.Contains("Spell") || a.Cur.Contains("Punch") || a.Cur.Contains("Melee") || a.Cur.StartsWith("atk_"))) return;
        // standing still: a relaxed idle out of combat; the guarded weapon / shield stance only while fighting
        a.TwoHanded = TwoHandStyle;
        a.Move(hv, floor, Game.D.Weapon != null && InCombat, HasShield && InCombat, _backpedal, _sprinting && hv > SprintSpeed * .6f);   // A-02: the sprint clip only while sprinting (a fast jog is still a jog)
    }
}
