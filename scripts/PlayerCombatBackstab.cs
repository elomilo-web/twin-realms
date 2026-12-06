using Godot;

namespace TwinRealms;

/// <summary>
/// Partial: the guard with any weapon, the dodge buffer, and the held cinematic backstab (data/tuning.json game.guard / roll / backstab).
/// 2026-12-05 (the owner: "L1 with any weapon needs to block, or with the right timing parry" / "parry will break poise, allowing for a
/// prompt to show; moving behind the target, hold light attack, and an animation will play of the player stabbing the enemy in the back"):
/// - Guard (Inputs.Guard: F / LB / L1) raises with every weapon and bare fists, not only a shield or two crossed blades (guard.anyWeapon).
///   Without a shield the share stopped comes from the weapon class (guard.weapon.*) and each blocked blow costs more stamina
///   (guard.weaponStaminaMul). Pressed just before a blow (guard.parryWindow) it parries: no damage, the foe's poise breaks and it reels
///   for parry.stun s, open to a riposte from the front or the held backstab from behind. Never in build mode (L1 is the next build slot).
/// - Backstab: a reeling (parried) foe, or one that is not hunting this hero (unaware, or fighting someone else), seen from behind
///   (within backstab.rearArc degrees of straight behind it, backstab.holdRange m of its edge) shows "Hold [Light Attack] — Backstab".
///   Holding light attack backstab.hold s snaps the hero behind it, the camera cuts close and low with letterbox bars (CineCam.cs), the
///   backstab clip plays (AT_Backstab / TH_Backstab, authored in Blender: tools/blender_anim/attacks.py), the hero immune to everything
///   new until the camera returns (BackstabImmune; damage over time from statuses applied before still ticks), and its blow (x backstab.cineMul, through the
///   normal hit path so a friend's copy sends it to the host) lands with a hit-stop, slow motion, blood and a shake; the foe falls on its
///   face (Enemy.Knockdown) and gets up after backstab.downTime s, or dies there. A tap instead is an ordinary light attack (the quick
///   riposte / backstab of PlayerCombat.CritTarget still applies). Bosses are immune (Enemy.CritOk): a parry only makes them reel briefly.
/// </summary>
public partial class Player
{
    // ------------------------------------------------------------------ guard with any weapon
    /// <summary>The guard can be raised now: any weapon (guard.anyWeapon), never in build mode or during the backstab.</summary>
    bool GuardOk => (Tune.F("guard.anyWeapon", 1) > .5f || CanGuard) && !(BuildMode && BlockWorld.Enabled) && !_bkOn;
    /// <summary>Share of a blocked blow stopped: a shield / crossed blades as before (PlayerDual.GuardReduction), else the weapon class's.</summary>
    float GuardRed()
    {
        if (HasShield || DualWielding) return GuardReduction();
        var w = Weapons.Get(Game.D.WType());
        string k = w.Id == "unarmed" ? "unarmed" : w.Ranged ? "ranged" : w.Hands > 1 ? "twoHanded" : w.Light ? "light" : "oneHanded";
        float def = k switch { "unarmed" => .25f, "ranged" => .3f, "twoHanded" => .6f, "light" => .35f, _ => .45f };
        return Mathf.Clamp(Tune.F("guard.weapon." + k, def) + Game.TS["block"] / 100f, .05f, .9f);
    }
    /// <summary>Stamina a blocked blow costs: guard.staminaBase + damage x stamina.blockPerDamage (x guard.weaponStaminaMul without a shield).</summary>
    float GuardStCost(HitInfo h)
    {
        float c = Tune.F("guard.staminaBase", 4f) + h.Damage * Tune.F("stamina.blockPerDamage", .3f);
        return HasShield ? c : c * Tune.F("guard.weaponStaminaMul", 1.35f);
    }

    // ------------------------------------------------------------------ parry spam (the owner: "spamming parry actually less likley to parry")
    float _guardSpam, _parryWin, _spamCueT; ulong _guardLastMs;
    /// <summary>Every physics frame before the guard is raised: a guard press within guard.spamWindow s of the last raises the spam level
    /// (which decays at guard.spamDecay a second), so mashing the key cannot fish for parries. Counted on the press, not the raise, so presses
    /// during a swing count too.</summary>
    void GuardSpamTick(bool captured, float dt)
    {
        _guardSpam = Mathf.Max(0, _guardSpam - Tune.F("guard.spamDecay", .8f) * dt); _spamCueT -= dt;
        if (!captured || !Input.IsActionJustPressed(Inputs.Guard)) return;
        ulong now = Time.GetTicksMsec();
        if (_guardLastMs > 0 && now - _guardLastMs < (ulong)(Tune.F("guard.spamWindow", 1.2f) * 1000f)) _guardSpam += 1;
        _guardLastMs = now;
        if (_guardSpam >= Tune.F("guard.spamCue", 1f) && _spamCueT <= 0)
        {   // the small cue: the guard is tired, a parry now is unlikely
            _spamCueT = Tune.F("guard.spamCueGap", 1f);
            FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.1f, 0), "Guard tired", new Color(.7f, .72f, .78f), .7f);
        }
    }
    /// <summary>The parry window of a guard raised now: ParryWindow x guard.spamStep^level, none from guard.spamZero up.</summary>
    float SpamParryWindow() => _guardSpam >= Tune.F("guard.spamZero", 2.2f) ? 0f : ParryWindow * Mathf.Pow(Mathf.Clamp(Tune.F("guard.spamStep", .5f), 0, 1), _guardSpam);

    // ------------------------------------------------------------------ dodge buffer
    ulong _rollBufUntil;
    /// <summary>The dodge key was pressed within roll.buffer s (a press late in a swing's active window rolls as soon as it may).</summary>
    bool RollWanted(bool captured)
    {
        ulong now = Time.GetTicksMsec();
        if (captured && Input.IsActionJustPressed(Inputs.Roll)) _rollBufUntil = now + (ulong)(Mathf.Max(0f, Tune.F("roll.buffer", .2f)) * 1000f);
        return captured && now < _rollBufUntil;
    }
    void RollBufClear() => _rollBufUntil = 0;

    // ------------------------------------------------------------------ the held backstab
    Enemy? _bkForce, _bkTgt; bool _bkOn, _bkCine; float _bkHold = -1, _bkEnd = -1; int _bkSerial = -1;
    /// <summary>The HUD prompt ("" = none): the key to hold and what it does.</summary>
    public string BackstabPrompt { get; private set; } = "";
    /// <summary>How far the hold has come (0..1), for the HUD.</summary>
    public float BackstabHold => _bkHold < 0 ? 0f : Mathf.Clamp(_bkHold / Mathf.Max(.05f, Tune.F("backstab.hold", .3f)), 0, 1);
    /// <summary>The cinematic backstab is playing.</summary>
    public bool BackstabCine => _bkOn;

    /// <summary>A foe open to the held backstab now: reeling from a parry or not hunting us, and we stand behind it within reach.</summary>
    Enemy? FindBackstab()
    {
        if (Tune.F("backstab.on", 1) < .5f || Dead || _atkT > 0 || _rollT > 0 || _bsT > 0 || _stagger > 0 || _castT > 0 || _heavyT > 0 || Mounted || Swimming || Flying
            || InBoat != null || !IsOnFloor() || W.Ranged || St < Tune.F("stamina.minToAct", 1f)) return null;
        Enemy? best = null; float bd = 99f; var me = GlobalPosition;
        float range = Tune.F("backstab.holdRange", 1.8f), cosArc = Mathf.Cos(Mathf.DegToRad(Tune.F("backstab.rearArc", 70f) * .5f));
        bool unaware = Tune.F("backstab.unaware", 1) > .5f;
        foreach (var node in GetTree().GetNodesInGroup("enemies"))
        {
            if (node is not Enemy e || e.Dead || !e.Active || !e.CritOk || e.KnockedDown) continue;
            if (!(e.RiposteOpen || (unaware && !e.HuntingMe))) continue;
            if (Mathf.Abs(e.GlobalPosition.Y - me.Y) > 1.2f) continue;
            var d = e.GlobalPosition - me; d.Y = 0; float dist = d.Length() - e.Def.R * e.ScaleF(); if (dist > range || dist > bd || d.LengthSquared() < 1e-4f) continue;
            var back = new Vector3(Mathf.Sin(e.Yaw), 0, Mathf.Cos(e.Yaw));   // straight behind the foe (its facing is -sin, -cos)
            if (back.Dot(-d.Normalized()) < cosArc) continue;
            best = e; bd = dist;
        }
        return best;
    }

    /// <summary>
    /// Every physics frame from the attack input (Player._PhysicsProcess). True = the attack key belongs to the backstab this frame (the
    /// hold is counting, or the cinematic plays): the ordinary light attack input is skipped.
    /// </summary>
    bool BackstabInput(bool captured, float dt)
    {
        if (_bkOn) { BackstabTick(dt); return true; }
        var tgt = captured ? FindBackstab() : null;
        BackstabPrompt = tgt != null ? $"Hold [{Inputs.KeyOf(Inputs.Attack)}] — Backstab" : "";
        if (_bkHold >= 0)
        {
            if (!captured || !Input.IsActionPressed(Inputs.Attack))
            {   // let go early: an ordinary light attack (a quick riposte / backstab where PlayerCombat.CritTarget finds one)
                _bkHold = -1;
                if (captured && !TryAttack(false)) { _hasQueue = true; _queuePower = false; _queueT = QueueWait(); }
                return true;
            }
            if (tgt == null) { _bkHold = -1; return false; }   // it turned round or got away: the held key swings as usual
            _bkHold += dt;
            if (_bkHold >= Tune.F("backstab.hold", .3f)) { _bkHold = -1; StartBackstab(tgt); }
            return true;
        }
        if (tgt != null && captured && Input.IsActionJustPressed(Inputs.Attack)) { _bkHold = 0; return true; }
        return false;
    }

    void StartBackstab(Enemy e)
    {
        BackstabPrompt = "";
        // snap behind it, facing its back (unless a wall stands in the way: then from where we are)
        var ef = new Vector3(-Mathf.Sin(e.Yaw), 0, -Mathf.Cos(e.Yaw));
        var to = e.GlobalPosition - ef * (e.Def.R * e.ScaleF() + Tune.F("backstab.snapGap", .45f)); to.Y = GlobalPosition.Y;
        if (Hitbox.WallCut(this, GlobalPosition + Vector3.Up, to + Vector3.Up, out _, GetRid()) == null)
        {
            GlobalPosition = SafeSpot(GlobalPosition, to); ResetPhysicsInterpolation();   // the snap can't end inside a wall or a block step
        }
        Velocity = Vector3.Zero; _walkV = Vector3.Zero; _hitKb = Vector3.Zero; _kb = Vector3.Zero;
        _recT = 0; _recPending = 0; _hasQueue = false; _heavyT = 0; _blocking = false;
        _bkForce = e; bool ok = TryAttack(false); _bkForce = null;   // the critical swing (CritTarget hands it this foe)
        if (!ok || _critTgt != e) return;
        _bkOn = true; _bkCine = true; _bkTgt = e; _bkEnd = -1; _bkSerial = _atkSerial;
        _critMul = Tune.F("backstab.cineMul", 4f);
        // the dedicated clip (tools/blender_anim/attacks.py backstab: grab, held beat, plunge, push deeper, rip out, flick) plays at its
        // authored length (backstab.clipTime / clipTimeTwoHand s) with the blow on its own hit moment; without it the riposte is stretched by swingMul
        if (_atk != null && Avatar.AttackDefs().TryGetValue(AtkAnim("backstab"), out var bd))
        {
            float hit = bd.Hit, w = Tune.F("backstab.activeWidth", .05f);
            _atk = new AttackDef { Dur = _atk.Dur, Wind = _atk.Wind, Hit = hit, Dmg = _atk.Dmg, Arc = Mathf.Max(_atk.Arc, 120f), Range = Mathf.Max(_atk.Range, 3f), Knock = 0, Stun = _atk.Stun,
                CritBonus = _atk.CritBonus, Finisher = _atk.Finisher, Pierce = _atk.Pierce, Keys = _atk.Keys, Act0 = hit - w, Act1 = hit + w, Step = 0 };
            _atkDur = TwoHandStyle ? Tune.F("backstab.clipTimeTwoHand", 2.8f) : Tune.F("backstab.clipTime", 2.6f);
        }
        else _atkDur *= Mathf.Max(.5f, Tune.F("backstab.swingMul", 1.35f));
        _atkT = _atkDur; if (_atk != null) NetAtkHit = _atk.Hit * _atkDur;
        e.Stun(_atkDur + .3f); _inv = Mathf.Max(_inv, _atkDur + Tune.F("backstab.tail", .5f));   // both held in place; the hero untouchable through it
        if (Rig != null) CineCam.Begin(Rig, this, e);
        Sfx.Play("swing", .9f, .7f); Inputs.Rumble(.2f, .3f, .1f);
    }

    /// <summary>The cinematic runs on until the swing ends plus backstab.tail s (or the hero is interrupted), then the camera returns.</summary>
    /// <summary>Through the whole cinematic (the snap to the camera's return) nothing new lands on the hero: no blow, no new status, no
    /// grab, and a stun from before it does not cut it short. Only damage over time from statuses already on the hero keeps ticking.</summary>
    public bool BackstabImmune => _bkOn && _bkCine;

    void BackstabTick(float dt)
    {
        bool over = Dead || _stagger > 0 || _bkTgt == null || !IsInstanceValid(_bkTgt) || BuildMode && BlockWorld.Enabled;
        if (_bkFallT > 0) { _bkFallT -= dt; if (_bkFallT <= 0) BackstabRip(); }
        if (_atkT <= 0 && _bkEnd < 0) _bkEnd = Tune.F("backstab.tail", .5f);
        if (_bkEnd >= 0) { _bkEnd -= dt; if (_bkEnd <= 0) over = true; }
        if (over) BackstabEnd();
    }
    void BackstabEnd()
    {
        if (_bkFallT > 0) BackstabRip();   // cut short (dead, build mode): the foe still drops
        _bkOn = false; _bkCine = false; _bkTgt = null; _bkHold = -1; _bkSerial = -1;
        CineCam.End();
    }

    /// <summary>The stab lands (PlayerCombat.HitEnemy, after the blow went through the normal hit path): the big impact and the fall.</summary>
    void BackstabImpact(Enemy e, Vector3 at)
    {
        var fall = e.GlobalPosition - GlobalPosition; fall.Y = 0;
        Feel.HitStop(Tune.F("backstab.hitStop", .14f));
        Feel.SlowMo(Tune.F("backstab.slowScale", .35f), Tune.F("backstab.slowTime", .6f));   // (both local only: Feel skips them online)
        float sh = Tune.F("backstab.shake", .4f); Rig?.Shake(sh); CineCam.Shake(sh);
        Fx.Burst(at, new Color(.5f, .02f, .03f), (int)Tune.F("backstab.blood", 40f), 7f, .7f, .1f);   // blood
        Fx.Burst(at, new Color(1f, .85f, .55f), 14, 9f, .25f, .05f);                                    // sparks
        SpellFx.Play("hit_spark", at, 2.4f);
        Sfx.Weapon(W.Id, "hit", .65f, 1f); Sfx.Play("hit", 1f, .55f); Inputs.Rumble(.9f, 1f, .35f);
        Ui.Flash(new Color(.55f, .05f, .05f));
        // the clip pushes the blade deeper and holds before ripping it out (at backstab.fallAt of the clip): a living foe stays on the
        // blade until then and falls as it comes out; a killed one goes down now as before
        float wait = (Tune.F("backstab.fallAt", .8f) - (_atk?.Hit ?? 1f)) * _atkDur;
        if (e.Dead || wait <= .02f || !_bkOn) e.Knockdown(fall, Tune.F("backstab.downTime", 2.2f));
        else { _bkFallT = wait; _bkFallDir = fall; _bkFallAt = at; e.Stun(wait + .2f); }
    }
    float _bkFallT = -1; Vector3 _bkFallDir, _bkFallAt;

    /// <summary>The rip out: a second spray of blood and the foe drops (BackstabTick counts _bkFallT down).</summary>
    void BackstabRip()
    {
        var e = _bkTgt; _bkFallT = -1; if (e == null || !IsInstanceValid(e)) return;
        Fx.Burst(_bkFallAt, new Color(.5f, .02f, .03f), (int)(Tune.F("backstab.blood", 40f) * .6f), 5f, .6f, .1f);
        Sfx.Play("hit", .8f, .45f); Inputs.Rumble(.5f, .6f, .2f); CineCam.Shake(Tune.F("backstab.shake", .4f) * .5f);
        if (!e.Dead) e.Knockdown(_bkFallDir, Tune.F("backstab.downTime", 2.2f));
    }
}
