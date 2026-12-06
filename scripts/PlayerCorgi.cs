using Godot;

namespace TwinRealms;

/// <summary>
/// The corgi on the hero's side (2026-12-06, data/corgi.json): the corgi form (owning a corgi unlocks it: no time limit, cooldown or mana;
/// free flight, hold Jump to rise and Roll to dive; build mode forced on with the hero's own materials at normal costs, digging faster and
/// placing quickly; no fighting; its own health, and at 0 the form ends, the hero dies and the corgi runs wild), the devour cutscene's hold
/// on the hero, and the hooks the corgi rules need (CorgiKill, the harm of blows taken in the form).
/// </summary>
public partial class Player
{
    public bool CorgiForm { get; private set; }
    public float CorgiFormHp, CorgiFormMax;
    CreatureModel? _cfModel; float _cfHurtT, _cfHold = -1; bool _cfBuildWas, _cfHid;

    /// <summary>The cutscene is over: the hero dies (Die is private to the hero).</summary>
    public void CorgiKill() { if (Dead) return; Hp = 0; Die(); }

    /// <summary>Why the corgi form cannot be taken now (null = it can).</summary>
    public string? CorgiFormWhy()
    {
        if (!CorgiWorld.Save.Owned) return "You need a corgi companion";
        if (Dead) return "You are down";
        if (CorgiCutscene.Active) return "Not now";
        if (Form != null) return "Change back from your other form first";
        if (Mounted) return "Dismount first";
        if (InBoat != null) return "Leave the boat first";
        if (!BlockWorld.Enabled || Dungeon.Active || Arenas.Active) return "Only out in the open world";
        return null;
    }
    public void CorgiFormToggle() { if (CorgiForm) CorgiFormEnd(); else CorgiFormStart(); }

    void CorgiFormStart()
    {
        if (CorgiFormWhy() is { } why) { Ui.Note(why, new Color(1f, .7f, .55f)); return; }
        var s = CorgiWorld.Save;
        CorgiForm = true; _cfBuildWas = BuildMode; BuildMode = true;
        CorgiFormMax = Mathf.Max(10f, Game.D.MaxHp() * CorgiWorld.F("form", "hpMul", 1f));
        CorgiFormHp = s.FormHp > 0 ? Mathf.Min(s.FormHp, CorgiFormMax) : CorgiFormMax; _cfHurtT = 99; _cfHold = Hp;
        _model.Visible = false; _horse.Visible = false;
        _cfModel = CreatureModel.Make("corgi", CorgiWorld.F("form", "height", .62f));
        if (_cfModel != null) { _cfModel.Name = "CorgiForm"; AddChild(_cfModel); _cfModel.Rotation = new Vector3(0, _modelYaw, 0); }
        Fx.Burst(GlobalPosition + Vector3.Up * .6f, new Color(1f, .6f, .78f), 24, 3.5f, .8f, .12f, -1f, "twirl"); Sfx.Play("shift", .5f, 1.5f);
        Ui.Banner("Corgi form", $"you are {s.Name}");
        Ui.Note($"Corgi form: hold {Inputs.KeyOf(Inputs.Jump)} to fly up, {Inputs.KeyOf(Inputs.Roll)} to dive; {Inputs.KeyOf(Inputs.Attack)} digs, {Inputs.KeyOf(Inputs.Heavy)} places your own blocks. No fighting. {Inputs.KeyOf(Inputs.ShapeLast)}: change back", new Color(1f, .8f, .9f));
        Flag.Event("CORGI form on"); Game.Notify();
    }
    public void CorgiFormEnd(bool silent = false)
    {
        if (!CorgiForm) return;
        CorgiForm = false; CorgiWorld.Save.FormHp = CorgiFormHp >= CorgiFormMax ? -1 : CorgiFormHp;
        if (_cfModel != null && IsInstanceValid(_cfModel)) _cfModel.QueueFree(); _cfModel = null;
        _model.Visible = Form == null; BuildMode = _cfBuildWas;
        if (Flying && !(Wings.Worn || Admin.CanFly)) Flying = false;
        if (!silent) { Fx.Burst(GlobalPosition + Vector3.Up * .8f, new Color(1f, .6f, .78f), 16, 3f, .6f, .1f, -1f, "twirl"); Ui.Note("You are yourself again", Ui.Dim); }
        Flag.Event("CORGI form off"); Game.Notify();
    }

    /// <summary>Every physics frame (after the form tick): the corgi's world, the form's upkeep (none), flight, health and body.</summary>
    void CorgiTick(float dt)
    {
        CorgiWorld.Tick(this, dt);
        if (_cfHid && !Dead && !CorgiCutscene.Active) { _cfHid = false; _model.Visible = !CorgiForm && Form == null; }   // back after being eaten
        if (!CorgiForm) return;
        bool captured = Input.MouseMode == Input.MouseModeEnum.Captured || BotKeys;
        if (Dead || !CorgiWorld.Save.Owned || Form != null || Mounted || InBoat != null || Dungeon.Active || Arenas.Active || !BlockWorld.Enabled) { CorgiFormEnd(true); return; }
        BuildMode = true; if (_model.Visible) _model.Visible = false;
        St = Game.D.MaxSt();   // no stamina drain in flight, no mana: the form has no cost
        // blows taken by other means than TakeHit (statuses, falls): the form's health pays them
        if (_cfHold >= 0 && Hp < _cfHold) { float lost = _cfHold - Hp; Hp = _cfHold; CorgiFormHurt(lost); if (!CorgiForm) return; }
        _cfHold = Hp;
        _cfHurtT += dt;
        if (_cfHurtT > CorgiWorld.F("form", "regenDelay", 6)) CorgiFormHp = Mathf.Min(CorgiFormMax, CorgiFormHp + CorgiFormMax * CorgiWorld.F("form", "regen", .04f) * dt);
        // hold Jump in the air to take off (no second press needed); Jump held keeps climbing (FlyMove)
        if (!Flying && captured && !IsOnFloor() && _airT > .15f && Input.IsActionPressed(Inputs.Jump)) { Flying = true; Sfx.Play("swing", .4f, 1.6f); }
        if (_cfModel != null && IsInstanceValid(_cfModel))
        {
            _cfModel.Rotation = new Vector3(0, _modelYaw, 0);
            _cfModel.Speed = new Vector2(Velocity.X, Velocity.Z).Length(); _cfModel.Airborne = Flying || (!IsOnFloor() && _airT > .3f);
            bool fp = Rig != null && Rig.FirstPerson; if (_cfModel.Visible == fp) _cfModel.Visible = !fp;
        }
    }
    void CorgiFormHurt(float dmg)
    {
        if (dmg <= 0) return;
        CorgiFormHp -= dmg; _cfHurtT = 0; Rig?.Shake(.08f);
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 1.2f, 0), "-" + Mathf.RoundToInt(dmg), new Color(1f, .5f, .7f));
        if (CorgiFormHp > 0) return;
        // the form's health is gone: it ends, the hero dies, and the corgi runs off wild
        CorgiFormEnd(true); CorgiWorld.LoseCorgi(GlobalPosition);
        Ui.Banner("Your corgi ran off", "the corgi form fell; it is wild again");
        Chat.System("Your corgi form was knocked out. You fall, and your corgi runs back to the wild.");
        Hp = 0; Die();
    }
    /// <summary>TakeHit: in the corgi form a blow lands on the form's health; during the devour cutscene nothing lands.</summary>
    bool CorgiTakeHit(HitInfo h)
    {
        if (CorgiCutscene.Active) return true;
        if (!CorgiForm) return false;
        if (_inv > 0) return true;
        int atkLvl = h.Attacker is Enemy al && IsInstanceValid(al) ? al.Level : Mathf.RoundToInt(Progression.RefLevel());
        float dmg = h.Damage * DamageMath.HeroTakenMul(Game.D, h.Type, atkLvl) * Statuses.TakenMul;
        _inv = .25f; Sfx.Play("hurt", .5f, 1.9f);
        CorgiFormHurt(Mathf.Max(1, dmg));
        return true;
    }
    /// <summary>Die: a death in the corgi form also loses the corgi.</summary>
    void CorgiOnDeath()
    {
        if (!CorgiForm) return;
        CorgiFormEnd(true); CorgiWorld.LoseCorgi(GlobalPosition);
    }

    /// <summary>The devour cutscene holds the hero where it says (true = nothing else this frame).</summary>
    bool CorgiCutTick(float dt)
    {
        if (!CorgiCutscene.Active) return false;
        if (Dead) return true;
        GlobalPosition = CorgiCutscene.HeroAt; Velocity = Vector3.Zero; _walkV = Vector3.Zero; Flying = false;
        _modelYaw = CorgiCutscene.HeroYaw;
        bool show = !CorgiCutscene.HeroHidden; if (_model.Visible != show) { _model.Visible = show; _cfHid = !show; }
        _av?.Play(CorgiCutscene.HeroClip, .12f);
        Animate(dt);
        return true;
    }
}
