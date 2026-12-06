using Godot;

namespace TwinRealms;

/// <summary>
/// Riding (A-19, every creature since 2026-12-06): one code path for the bought horse and for any captured creature tall enough to carry
/// the hero (Shapeshift.WhyRide). Mount key: the pet ridden last (PlayerStats.LastRide), else the active pet, else the horse; the Pets
/// menu's Ride button rides that pet straight away (it comes out of its cube under you and becomes the active pet). The hero sits on the
/// species' own model (an Enemy body): an animal at its saddle at riding size, a humanoid piggy-back or on its shoulders, a slime or golem
/// on top, a dragon on its back (MountSeat, Shapeshift.cs); a short creature shrinks the rider. Speed, gallop (sprint key, drains the mount's
/// stamina), jump and flight (flyers: Jump in the air) come from the species and its level (PetDb.Mount, pets.json rules mount*); swimmers
/// (shapeshift.json "swim") keep their rider in deep water. While ridden the pet does not fight by itself; the pet order key makes it use
/// its strongest attack (PetWorld.RiderSkill). Death, dungeons, the arena, boats, deep water (non-swimmers) and MountBlock end the ride; the
/// pet then follows again. The body capsule and the camera grow with the mount. Friends see the species through the pose packet
/// (MountNetCode, RemoteHeroMount.cs). Dev: /ride &lt;enemyId&gt;.
/// </summary>
public partial class Player
{
    Node3D? _petMount; Enemy? _petBody; float _mountY = .9f;
    string _mountSpecies = ""; bool _mountIsPet, _mountTired; MountStats _ms;
    /// <summary>The mount's stamina (gallop, flight) and its maximum; 0 / 0 on foot.</summary>
    public float MountSt, MountStMax;
    /// <summary>Set by other systems to a reason (e.g. "You cannot ride in beast form") to forbid riding; "" allows it. A ride in progress ends.</summary>
    public string MountBlock = "";
    /// <summary>The species ridden right now ("" on foot or on the plain fallback horse).</summary>
    public string MountSpecies => Mounted ? _mountSpecies : "";
    public bool MountIsPet => Mounted && _mountIsPet;
    public bool MountFlies => Mounted && _ms.Flies;
    /// <summary>May the hero take off / stay in the air: on a flying mount, or on foot with the Golden Wings.</summary>
    bool FlightOk => Mounted ? _ms.Flies : (Wings.Worn || Admin.CanFly || CorgiForm);   // (the corgi form flies freely: PlayerCorgi.cs)
    float MountJumpMul => Mounted ? Mathf.Max(.3f, _ms.Jump) : 1f;
    /// <summary>For the pose packet: 0 on foot, 1 the plain horse, 10 + species number for a creature mount.</summary>
    float MountNetCode { get { if (!Mounted) return 0; int i = _mountSpecies == "" ? -1 : PetDb.MountIndex(_mountSpecies); return i < 0 ? 1 : 10 + i; } }

    static readonly Color RideBlue = new(0.7f, 0.8f, 1);
    Vector3 _riderBase = Vector3.One; bool _riderScaled;   // a short mount shrinks the rider (MountSeat.RiderScale); the rig's own scale comes back after

    /// <summary>The mount key: get down, or ride the last pet ridden, else the active pet, else the horse.</summary>
    public void ToggleMount(bool forceOff = false)
    {
        if (forceOff || Mounted) { Dismount(); return; }
        if (Dead) return;
        if (MountBlock != "") { Ui.Note(MountBlock, RideBlue); return; }
        if (Dungeon.Active || Arenas.Active) { Ui.Note("No riding here", RideBlue); return; }
        if (InBoat != null) return;
        var d = Game.D; string? why = null;
        PetState? last = null; if (d.LastRide != "") foreach (var p in d.Pets) if (p.Id == d.LastRide) { last = p; break; }
        var act = PetWorld.Active;
        if (last != null) { why = Shapeshift.WhyRide(this, last.Species, last, false); if (why == null) { RidePet(last); return; } }
        if (act != null && act != last) { string? w2 = Shapeshift.WhyRide(this, act.Species, act, false); if (w2 == null) { RidePet(act); return; } why ??= w2; }
        if (!d.Horse) { Ui.Note(why != null ? why + ". (Brynn sells a horse.)" : "You do not own a horse. Brynn sells one. (A captured creature can carry you too: Pets menu, Ride.)", RideBlue); return; }
        if (Swimming) { Ui.Note("You cannot mount in deep water", RideBlue); return; }
        if (why != null) Ui.Note(why + ": you take your horse", RideBlue);
        MountUp(EnemyDb.Has("horse") ? "horse" : "", d.Level, null);
    }

    /// <summary>Ride this pet now (the Pets menu's Ride, the mount key): it becomes the active pet and comes out of its cube under you.</summary>
    public void RidePet(PetState p)
    {
        string? why = Shapeshift.WhyRide(this, p.Species, p, false);
        if (why != null) { Ui.Note(why, RideBlue); return; }
        if (Mounted) Dismount();
        if (Game.D.ActivePet != p.Id) PetWorld.SetActive(p.Id);
        Game.D.LastRide = p.Id;
        MountUp(p.Species, p.Level, p);
    }

    /// <summary>/ride: any creature at the hero's level, no pet behind it. Returns the text for the command bar.</summary>
    public string RideSpecies(string species, bool dev)
    {
        string? why = Shapeshift.WhyRide(this, species, null, dev);
        if (why != null) { Ui.Note(why, RideBlue); return why; }
        if (Form != null) FormRevert(true);
        if (Mounted) Dismount();
        MountUp(species, Game.D.Level, null);
        return $"riding a {PetDb.Species(species).Name} (seat {_mountY:0.00} m, speed {_ms.Speed:0.0} m/s{(_ms.Flies ? ", flies" : "")}{(Shapeshift.Swimmer(species) ? ", swims" : "")})";
    }

    void MountUp(string species, int level, PetState? pet)
    {
        if (Sneaking) ToggleSneak(false);
        Mounted = true; _horse.Visible = true; _mountIsPet = pet != null; _mountTired = false; _mountSpecies = species;
        if (pet != null) { PetWorld.Riding = true; PetWorld.Despawn(); }
        float rs = 1f, top = HeroH, rad = HeroR, hs = HeroScale;   // (hs: game.scale.hero, the rider's own size)
        if (species != "")
        {   // the species' own model under the hero; the box horse stays as the fallback when the data has no horse
            _ms = PetDb.Mount(species, level, pet); _ms.Flies = Shapeshift.Flies(species);
            foreach (var c in _horse.GetChildren()) if (c is MeshInstance3D mi) mi.Visible = false;
            var holder = new Node3D(); _horse.AddChild(holder);
            _petBody = Enemy.MakeBody(species, level); holder.AddChild(_petBody); _petMount = holder;
            float hip = MountSeat.Place(_petBody, species, holder); rs = MountSeat.RiderScale(species);
            _mountY = Mathf.Clamp(hip - MountSeat.HipH * rs * hs, .2f, 4.6f);
            top = _petBody.HeightM() * holder.Scale.X; rad = EnemyDb.Get(species).R * holder.Scale.X;
        }
        else { _ms = new MountStats { Speed = 10.5f, Gallop = 13f, Jump = 1f, Stamina = 80 }; _mountY = .9f; }
        _riderBase = _model.Scale; _riderScaled = rs < .999f; if (_riderScaled) _model.Scale = _riderBase * rs;   // (the rig carries the race's height and bulk)
        MountStMax = MountSt = Mathf.Max(10, _ms.Stamina);
        // the capsule covers mount and rider; the camera rises with the seat and pulls back for a big mount
        BodySize(Mathf.Clamp(Mathf.Max(top, _mountY + 1.7f * rs * hs), HeroH, 3.6f), Mathf.Clamp(rad, HeroR, .7f));
        ViewH = 1.6f * rs * hs + _mountY * .8f; ViewExtra = Mathf.Clamp((Mathf.Max(top, _mountY + 1.6f * hs) - 2.4f) * .6f, 0f, 5f);
        string nm = pet != null ? pet.Name() : species != "" && species != "horse" ? PetDb.Species(species).Name : "";
        Ui.Note(nm != "" ? $"You ride {nm}" + (_ms.Flies ? $" ({Inputs.KeyOf(Inputs.Jump)} in the air to fly)" : "") + (Shapeshift.Swimmer(species) ? " (it swims)" : "") : "You mount your horse", new Color(0.8f, 0.9f, 1));
    }

    void Dismount()
    {
        bool was = Mounted; Mounted = false; _horse.Visible = false; if (Flying && !(Wings.Worn || Admin.CanFly)) Flying = false;
        if (_petMount != null) { _petMount.QueueFree(); _petMount = null; _petBody = null; foreach (var c in _horse.GetChildren()) if (c is MeshInstance3D mi) mi.Visible = true; }
        _mountY = .9f; MountSt = MountStMax = 0; if (_riderScaled) { _model.Scale = _riderBase; _riderScaled = false; }
        if (was && Form == null) BodyNormal();
        if (_mountIsPet) { PetWorld.Riding = false; if (was && PetWorld.Active is { } pa) pa.Stay = false; }   // the pet comes out beside us and follows again
        _mountIsPet = false; _mountSpecies = "";
    }

    /// <summary>Ground speed on the mount this frame: a canter, or a gallop while the sprint key is held and the mount has breath left.</summary>
    float MountMove(bool sprintHeld, bool moving, float dt)
    {
        if (_mountTired && MountSt >= MountStMax * PetDb.R("mountTiredResume", .3f)) _mountTired = false;
        bool gallop = sprintHeld && moving && !_mountTired && MountSt > 0 && IsOnFloor();
        if (gallop) { MountSt = Mathf.Max(0, MountSt - PetDb.R("mountGallopDrain", 9) * dt); _mountRest = 1f; if (MountSt <= 0) { _mountTired = true; Ui.Note("Your mount is winded", new Color(1f, .8f, .6f)); } }
        return gallop ? _ms.Gallop : _ms.Speed;
    }
    float _mountRest;

    /// <summary>Flight on a flying mount: Jump climbs, Roll dives; it drains the mount's stamina and with none left it can only glide down.</summary>
    void MountFly(Vector3 dir, float moveMul, bool captured, float dt, ref Vector3 v)
    {
        float speed = _ms.FlySpeed * moveMul * Statuses.SpeedMul; bool spent = MountSt <= 0;
        var target = dir * speed; float acc = Accel * 1.2f * dt;
        v.X = Mathf.MoveToward(v.X, target.X, acc); v.Z = Mathf.MoveToward(v.Z, target.Z, acc);
        v.Y += _gravity * dt;   // the wings hold us up: undo this frame's gravity
        float vy = spent ? -PetDb.R("mountGlideSink", 3) : captured && Input.IsActionPressed(Inputs.Jump) ? PetDb.R("mountFlyClimb", 8) : captured && Input.IsActionPressed(Inputs.Roll) ? -PetDb.R("mountFlyDive", 13) : 0f;
        v.Y = Mathf.MoveToward(v.Y, vy, 30f * dt);
        if (!spent) { MountSt = Mathf.Max(0, MountSt - PetDb.R("mountFlyDrain", 5) * dt); _mountRest = 1f; if (MountSt <= 0) Ui.Note("Your mount is spent: it glides down", new Color(1f, .8f, .6f)); }
        if (dir.LengthSquared() > .01f) _modelYaw = Mathf.LerpAngle(_modelYaw, Util.YawTo(dir.X, dir.Z), 1f - Mathf.Exp(-5f * dt));
    }

    /// <summary>Every physics tick (PetWorld.Tick): the mount's breath comes back; places and states that do not allow riding end the ride.</summary>
    internal void MountTick(float dt)
    {
        if (!Mounted) return;
        string why = Swimming && !Shapeshift.Swimmer(_mountSpecies) ? "Your mount will not swim: you slide off" : MountBlock != "" ? MountBlock : Dungeon.Active || Arenas.Active ? "No riding here" : "";
        bool lost = _mountIsPet && (PetWorld.Active == null || PetWorld.Active.Ko() || PetWorld.Active.Species != _mountSpecies);
        if (Dead || InBoat != null || lost || why != "") { ToggleMount(true); if (why != "" && !Dead) Ui.Note(why, RideBlue); return; }
        _mountRest -= dt;
        if (_mountRest <= 0 && !Flying) MountSt = Mathf.Min(MountStMax, MountSt + PetDb.R("mountStaminaRegen", 7) * dt);
    }

    /// <summary>Each frame from Animate: the mount turns with us, its gait follows our speed, it beats its wings in the air.</summary>
    void MountAnimate()
    {
        _horse.Rotation = new Vector3(0, _modelYaw, 0);
        if (_petBody == null || _petMount == null || !IsInstanceValid(_petBody)) return;
        _petBody.PetVel = new Vector3(Velocity.X, 0, Velocity.Z) / Mathf.Max(.3f, _petMount.Scale.X);
        _petBody.PetAir = Flying || (_ms.Flies && !IsOnFloor() && _airT > .3f);
    }
    /// <summary>The mount plays its bite (the rider's pet skill).</summary>
    public void MountSwing() { if (_petBody != null && IsInstanceValid(_petBody)) _petBody.PetSwing(.3f); }
}
