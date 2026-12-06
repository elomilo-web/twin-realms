using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Spell channelling (the owner, 2026-12-05; rules in data/channel.json via SpellChannel.cs, docs/CHANNEL.md). Hold a spell's hotbar key past
/// the tap time and the hero channels it: energy gathers (ChannelFx), the hero glows, rises and levitates (the "levitate" clip, the model
/// lifted, the body held: no falling) and cannot move (heals, buffs, wards and auras may glide at levitate.moveMul). Ground spells still aim
/// while held. Releasing casts the spell at the power reached on an exponential curve (SpellChannel.Mul: the last second is worth the most);
/// at tiers it changes (SpellChannel.Variant), and a FULL channel of a damage spell tears up the land where it lands (ChannelBlast).
/// Mana: the spell's cost is paid when the channel starts and never comes back; the channel then drains drainPerSec x cost each second;
/// running dry casts it at the power reached. The cooldown starts only when it goes off. A broken channel (stagger, stun, knockdown,
/// death, dodge, mount, water, being seized, the dodge key, the locked target gone) refunds nothing and starts no cooldown.
/// Not the same thing as the resurrect / revive channel (PlayerDowned.cs: ChannelT, Channeling); everything here is SpellChannel* / _ch*.
/// </summary>
public partial class Player
{
    bool _chOn, _chOut, _chMove, _chAimed, _chHadLock; string _chId = "", _chType = "physical";
    float _chT, _chFrac, _chFull = 4f, _chLift, _chBaseMp, _chNetT; int _chTier, _chIdle; Enemy? _chLock;
    /// <summary>Set only while a channelled cast runs Execute: each projectile it fires is handed here (drawn huge, its landing blasts the land).</summary>
    System.Action<Projectile>? _chanShot;

    /// <summary>A spell is being channelled right now.</summary>
    public bool SpellChanneling => _chOn;
    /// <summary>For the HUD: 0..1 of the full channel while channelling, -1 otherwise.</summary>
    public float SpellChannelFrac => _chOn ? _chFrac : -1f;
    /// <summary>The tier reached (0..3, 3 = full).</summary>
    public int SpellChannelTier => _chOn ? _chTier : 0;
    /// <summary>The channelled spell's name ("" when none).</summary>
    public string SpellChannelName => _chOn ? Skills.Get(_chId)?.Name ?? "" : "";
    /// <summary>How high the model floats (metres): rises while channelling, sinks back after.</summary>
    public float ChannelLift => _chLift;

    // ---------------------------------------------------------------- the hold (called from SkillKeys while a hotbar key is held)
    /// <summary>True when the channel owns this held key: waiting out the tap time, channelling, or just released / broken.</summary>
    bool ChannelHold(SkillDef k, string act, float dt)
    {
        if (!SpellChannel.Can(k)) return false;
        bool held = Input.IsActionPressed(act);
        if (!_chOn)
        {
            if (!held)
            {   // let go before the channel began: a plain tap-cast (no channel math, no old charge)
                int s = _holdSlot; Vector3? at = _aimDisc != null ? _aimAt : null; EndHold(); TryCast(s, at, 0); return true;
            }
            if (_holdT < SpellChannel.TapTime) return true;
            // still finishing the last action (a cast, a swing): the held key waits for it instead of being dropped without a word
            // (autoplay round 11: a hold pressed during the previous spell's cast never channelled)
            if (Busy && !Dead) return true;
            if (!ChannelStart(k)) EndHold();
            return true;
        }
        ChannelProgress(dt);
        if (!_chOn) return true;
        bool overHeld = _chFrac >= 1f && _chT >= _chFull + SpellChannel.HoldAtFull;
        if (!held || _chOut || overHeld) { ChannelRelease(); EndHold(); }
        return true;
    }

    /// <summary>The channel begins: the spell's cost is paid now (never refunded); no cooldown yet.</summary>
    bool ChannelStart(SkillDef k)
    {
        string id = k.Id; var c = Skills.Compute(id);
        if (CdOf(id) > 0 || Busy || Dead || Mounted) return false;
        if (!WeaponTagOk(c.Def, out var why)) { Ui.Note(why, new Color(1, .6f, .5f)); return false; }
        if (!Affords(Mp, c.Mp)) { Ui.Note($"Not enough mana ({Mp:0}/{c.Mp:0})", new Color(0.4f, 0.65f, 1f)); LogCast(CastPath.Channel, id, $"blocked: mana {Mp:0.0}/{c.Mp:0.0}"); return false; }
        if (!Affords(St, c.St)) { Ui.Note($"Not enough stamina ({St:0}/{c.St:0})", new Color(0.6f, 0.9f, .7f)); return false; }
        PayMp(c.Mp); if (c.St > 0) UseStamina(c.St);
        if (Proficiency.IsSpell(k)) RuneEvent("spell");   // "when you cast a spell" trigger runes (TriggerRunes.cs); the caster rule is in WeaponTagOk above
        _chOn = true; _chOut = false; _chId = id; _chType = c.Type; _chT = 0; _chFrac = 0; _chTier = 0; _chIdle = 0; _chNetT = 0;
        _chBaseMp = c.Mp; _chFull = SpellChannel.FullTime(k); _chMove = SpellChannel.MoveWhile(k); _chAimed = _aimDisc != null;
        // a locked foe is the channel's target: if it dies or vanishes first, the channel breaks (the soft target does not count)
        _chLock = !_chAimed && !SelfKinds.Contains(k.Kind) && Targeting.Current is Enemy le && IsInstanceValid(le) && !le.Dead ? le : null; _chHadLock = _chLock != null;
        FaceAim();
        ChannelFx.Begin(this, id, c.Type, Dmg.TypeColor(c.Type), true);
        if (Net.Active) Net.I?.ChanBegin(id, c.Type);
        Sfx.Play(c.Type == "frost" ? "ice" : c.Type == "lightning" ? "zap" : c.Type == "holy" ? "heal" : "fire", .6f, .8f);
        LogCast(CastPath.Channel, id, $"channel started: paid {c.Mp:0} mp {c.St:0} st (never refunded), no cooldown until it goes off, full in {_chFull:0.0}s");
        return true;
    }

    /// <summary>One frame of channelling: time, mana drain, tiers, the effects and the friends' copy.</summary>
    void ChannelProgress(float dt)
    {
        _chIdle = 0; _chT += dt; _chFrac = Mathf.Clamp(_chT / Mathf.Max(.1f, _chFull), 0, 1);
        float drain = SpellChannel.Drain * _chBaseMp * dt;
        if (drain > 0) { if (Mp <= drain) { Mp = 0; _chOut = true; } else Mp -= drain; }   // dry: it goes off at the power reached (ChannelHold)
        int tier = SpellChannel.TierOf(_chFrac);
        if (tier > _chTier)
        {
            _chTier = tier; ChannelFx.TierUp(this, tier); if (Net.Active) Net.I?.ChanTier(tier);
            var col = Dmg.TypeColor(_chType).Lerp(Colors.White, .35f);
            FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.6f + _chLift, 0), SpellChannel.TierName(tier), tier >= 3 ? new Color(1f, .85f, .4f) : col, tier >= 3 ? .9f : .65f);
            Inputs.Rumble(.15f * tier, .25f * tier, .12f);
        }
        if (_chMove && Rig != null) { var (tp, th) = ChannelTarget(); if (th) { var d = tp - GlobalPosition; if (new Vector2(d.X, d.Z).Length() > .5f) _modelYaw = Mathf.LerpAngle(_modelYaw, Util.YawTo(d.X, d.Z), 1f - Mathf.Exp(-10f * dt)); } }
        var (t, has) = ChannelTarget();
        ChannelFx.Progress(this, _chFrac, _chTier, t, has);
        _chNetT -= dt; if (_chNetT <= 0 && Net.Active) { _chNetT = 1f / SpellChannel.NetRate; Net.I?.ChanProgress(_chId, _chType, _chFrac, _chTier, t, has, _chLift); }
    }

    /// <summary>Where the spell will land: the aimed ground point, the locked foe, the crosshair; self spells have none.</summary>
    (Vector3 at, bool has) ChannelTarget()
    {
        var k = Skills.Get(_chId); if (k == null) return (GlobalPosition, false);
        if (_chAimed) return (_aimAt, true);
        if (_chLock != null && IsInstanceValid(_chLock)) return (_chLock.GlobalPosition + Vector3.Up * _chLock.HeightM() * .5f, true);
        if (SelfKinds.Contains(k.Kind)) return (GlobalPosition, false);
        return (AimPoint(k.Kind == "chain" ? Mathf.Max(10f, k.Range) : 60f).point, true);
    }

    /// <summary>The skill as it goes off after a channel to fraction f at tier: the exponential curve, then the tier variants.</summary>
    SkillCalc ChannelCalc(string id, float f, int tier)
    {
        var c = Skills.Compute(id); var k = c.Def;
        c.Charge = f; c.Dmg *= SpellChannel.Mul(f, SpellChannel.MaxDmg); c.Radius *= SpellChannel.Mul(f, SpellChannel.MaxRadius);
        c.Heal *= SpellChannel.Mul(f, SpellChannel.MaxHeal); c.Speed *= SpellChannel.Mul(f, SpellChannel.MaxSpeed);
        if (k.Kind != "strike") c.Dur *= SpellChannel.Mul(f, SpellChannel.MaxDur);   // zones, beams, buffs, auras last longer (a strike's Dur means nothing)
        SpellChannel.Variant(k, c.Type, tier).Apply(c);
        return c;
    }

    /// <summary>The spell goes off at the power reached: the cooldown starts now; the variants, terrain blasts and blessing follow.</summary>
    void ChannelRelease()
    {
        string id = _chId; float f = _chFrac; int tier = _chTier; bool aimed = _chAimed; var aimAt = _aimAt;
        var (tgt, has) = ChannelTarget(); var lockE = _chLock != null && IsInstanceValid(_chLock) && !_chLock.Dead ? _chLock : null;
        ChannelEnd();
        var k = Skills.Get(id); if (k == null || Dead) { ChannelFx.Cancel(this); if (Net.Active) Net.I?.ChanCancel(); return; }
        var c = ChannelCalc(id, f, tier); c.At = aimed ? aimAt : null;
        var vr = SpellChannel.Variant(k, c.Type, tier);
        StartCd(id, c.Cd);
        LogCast(CastPath.Channel, id, $"channel released at {f:0.00} (tier {tier}): x{SpellChannel.Mul(f, SpellChannel.MaxDmg):0.00} damage, cooldown {c.Cd:0.00}s started");
        ChannelFx.Release(this, tier, tgt, has, f);
        if (Net.Active) Net.I?.ChanRelease(tier, tgt, has, f);
        if (vr.Note != "") FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.9f + _chLift, 0), vr.Note, new Color(1f, .86f, .45f), 1.1f);
        if (lockE != null) FaceAim(); else if (has) { var d = tgt - GlobalPosition; if (new Vector2(d.X, d.Z).Length() > .3f) _modelYaw = Util.YawTo(d.X, d.Z); }
        ChannelCast(c, k, lockE, f, tier, vr);
    }

    /// <summary>Executes the channelled skill and its full-channel extras.</summary>
    void ChannelCast(SkillCalc c, SkillDef k, Enemy? lockE, float f, int tier, SpellChannel.Changes vr)
    {
        var col = Dmg.TypeColor(c.Type);
        bool full = tier >= 3, harm = c.Dmg > 0 && c.Heal <= 0;
        float br = full && harm ? SpellChannel.BlastFor(k.Kind, c.Radius) : 0;
        // the foes the chain will strike, found the way Execute walks them (before it hits them: a kill must not change the list)
        var chained = full && vr.StrikeEach && k.Kind == "chain" ? ChainTargets(c, lockE) : null;
        if (k.Kind == "projectile" && (vr.Scale > 1.01f || br > 0))
            _chanShot = p =>
            {
                if (vr.Scale > 1.01f) p.Scale = Vector3.One * vr.Scale;
                if (br > 0) { var prev = p.OnEnd; p.OnEnd = at => { prev?.Invoke(at); ChannelBlast.At(at, br, col, p.Vel); }; }
            };
        try
        {
            if (k.Kind == "enchant") ChannelEnchant(c, SpellChannel.Mul(f, SpellChannel.MaxHeal));   // the aura's potency (heal, buffs) grows with the channel
            else Execute(c, lockE);
        }
        finally { _chanShot = null; }
        if (full) Rig?.Shake(.25f);
        // ---- what lands where, for the blasts
        if (br > 0 && k.Kind == "strike")
        {
            var at = c.At ?? _fuAt ?? Ground(GlobalPosition);
            for (int i = 0; i < Mathf.Max(1, c.Count); i++)
            {
                var p = i == 0 ? at : Ground(Around(at, i, c.Count, c.Radius * 1.6f)); float when = Mathf.Max(.05f, c.Delay + .12f * i) + .02f;   // the same spots and times as Execute's strikes
                GetTree().CreateTimer(when).Timeout += () => ChannelBlast.At(p, br, col);
            }
        }
        if (br > 0 && k.Kind == "nova") ChannelBlast.At(GlobalPosition + Vector3.Up * .6f, br, col);
        if (br > 0 && k.Kind == "beam")
        {
            float range = c.Range > 3 ? c.Range : 28f;
            for (float t = .25f; t < Mathf.Max(.3f, c.Dur); t += SpellChannel.BeamEvery)
                GetTree().CreateTimer(t).Timeout += () => { if (!Dead && IsInstanceValid(this)) { var ap = AimPoint(range).point; ChannelBlast.At(ap, br, col, ap - (GlobalPosition + Vector3.Up)); } };
        }
        // ---- a second, larger ring
        if (full && vr.SecondRing > 0 && k.Kind == "nova")
        {
            var c2 = ChannelCalc(k.Id, f, tier); c2.Radius *= vr.SecondRing; c2.Dmg *= SpellChannel.RingShare; float br2 = br > 0 ? Mathf.Min(br * 1.3f, SpellChannel.BlastFor("nova", c2.Radius)) : 0;
            GetTree().CreateTimer(SpellChannel.RingDelay).Timeout += () => { if (Dead || !IsInstanceValid(this)) return; NovaAt(c2, GlobalPosition, true); if (br2 > 0) ChannelBlast.At(GlobalPosition + Vector3.Up * .6f, br2, col); };
        }
        // ---- a lightning strike on every foe the chain struck
        if (chained != null)
        {
            var cs = ChannelCalc(k.Id, f, tier); cs.Dmg *= SpellChannel.StrikeShare; cs.Radius = Mathf.Max(cs.Radius, SpellChannel.StrikeRadius); cs.Delay = SpellChannel.StrikeDelay;
            float bc = br > 0 ? SpellChannel.BlastFor("chain", cs.Radius) : 0;
            for (int i = 0; i < chained.Count; i++)
            {
                var e = chained[i]; if (!IsInstanceValid(e)) continue; var at = Ground(e.GlobalPosition); float late = SpellChannel.StrikeGap * i;
                var z = new SkillZone { Calc = cs, Col = col, Strike = true, Late = late }; Game.Root!.AddChild(z); z.GlobalPosition = at;
                if (bc > 0) GetTree().CreateTimer(cs.Delay + late + .02f).Timeout += () => ChannelBlast.At(at, bc, col);
            }
        }
        // ---- Font of Life: the party is blessed
        if (full && vr.Bless) BlessParty(Mathf.Max(c.Radius, SpellChannel.BlessRadius));
    }

    /// <summary>The foes a chain spell will strike from here, walked as Execute walks them.</summary>
    List<Enemy> ChainTargets(SkillCalc c, Enemy? forced)
    {
        var l = new List<Enemy>(); var (_, cur) = Aim(c.Def.Range, forced); cur ??= NearestFoe(28f);
        int n = System.Math.Max(1, c.Chain) + (c.Def.Id == "zap" ? (int)Game.TS["chain"] : 0); var seen = new HashSet<Enemy>();
        while (cur != null && l.Count < n) { l.Add(cur); seen.Add(cur); cur = NearestFoe(c.Jump, cur.GlobalPosition, seen); }
        return l;
    }

    /// <summary>Enchant (PlayerSkillsExtra.Enchant) with the aura's potency raised by the channel: our hero and the party in its (grown) radius.</summary>
    void ChannelEnchant(SkillCalc c, float potMul)
    {
        var k = c.Def; float pot = (1 + Skills.RankP * ((Game.D.Skills.GetValueOrDefault(k.Id)?.Rank ?? 1) - 1) / 100f) * potMul;
        ApplyEnchant(k.Id, pot, c.Dur, Game.D.Name); int n = 1;
        if (Net.Active && Net.I != null)
        {
            var party = Net.I.MyParty;
            foreach (var kv in Net.I.Heroes)
            {
                var h = kv.Value; if (!IsInstanceValid(h) || !h.HasPose || h.Dead || h.Zone != Net.MyZone) continue;
                if (party != null && !party.Members.Contains(kv.Key)) continue;
                if (Flat(h.GlobalPosition - GlobalPosition).Length() > c.Radius) continue;
                Net.I.SendEnchant(kv.Key, k.Id, pot, c.Dur); n++;
            }
        }
        var col = new Color(1f, .85f, .45f).Lerp(Dmg.TypeColor(c.Type), .4f);
        SpellStyles.Nova(GlobalPosition, c.Radius, c.Type, .8f + .6f * c.Charge); Vfx.Flash(GlobalPosition + Vector3.Up * 2f, col, 4f, c.Radius, .5f);
        SpellFx.Skill(k.Id, "ground", GlobalPosition, FxFit(k.Id, "ground", c.Radius));
        if (n > 1) Ui.Note($"{k.Name} reaches {n - 1} {(n == 2 ? "ally" : "allies")}", col);
    }

    /// <summary>Font of Life: blesses us and every party member on our floor within r metres (each friend's game applies it, NetChannel).</summary>
    void BlessParty(float r)
    {
        float dur = SpellChannel.BlessDur; Bless(dur, ""); int n = 0;
        if (Net.Active && Net.I is { } net && net.MyParty is { } party)
            foreach (var kv in net.Heroes)
            {
                var h = kv.Value; if (!IsInstanceValid(h) || !h.HasPose || h.Dead || h.Zone != Net.MyZone || !party.Members.Contains(kv.Key)) continue;
                if (Flat(h.GlobalPosition - GlobalPosition).Length() > r) continue;
                net.ChanBless(kv.Key, dur); n++;
            }
        Vfx.Ring(GlobalPosition + Vector3.Up * .15f, r, new Color(1f, .9f, .55f), .9f);
        if (n > 0) Ui.Note($"{SpellChannel.BlessName}: {n} {(n == 1 ? "ally" : "allies")} blessed", new Color(1f, .9f, .55f));
    }
    /// <summary>The blessing lands on our hero (from our own Font of Life, or a party member's: from = their name).</summary>
    public void Bless(float dur, string from)
    {
        if (Dead || dur <= 0) return;
        Buffs.RemoveAll(b => b.id == "blessed"); Buffs.Add(("blessed", SpellChannel.BlessMods(), dur)); Game.RecalcTree();
        SpellStyles.Buff(this, "holy", 1.5f, new Color(1f, .9f, .55f));
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.7f, 0), SpellChannel.BlessName + (from != "" ? $" ({from})" : ""), new Color(1f, .9f, .55f), .9f);
    }

    // ---------------------------------------------------------------- ending, breaking, watching
    void ChannelEnd() { _chOn = false; _chOut = false; _chLock = null; _chHadLock = false; }
    /// <summary>The channel breaks: no refund, no cooldown, everything fizzles. why = "" for no message (death, a teleport).</summary>
    public void ChannelFail(string why)
    {
        if (!_chOn) return; string id = _chId;
        ChannelEnd(); EndHold();
        ChannelFx.Cancel(this); if (Net.Active) Net.I?.ChanCancel();
        LogCast(CastPath.Channel, id, $"channel broken ({(why == "" ? "quietly" : why)}): no refund, no cooldown");
        if (why != "")
        {
            Ui.Note("Channel broken: " + why, new Color(1f, .6f, .5f));
            FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.4f, 0), "Channel broken", new Color(1f, .55f, .45f), .7f);
            Sfx.Play("hit", .5f, .7f);
        }
    }

    /// <summary>Every physics frame, before anything returns early: the levitation height, and whatever breaks the channel.</summary>
    void SpellChannelWatch(float dt)
    {
        float h = SpellChannel.Height;
        if (_chOn && _chT > SpellChannel.LevitateAfter)
        {
            float u = Mathf.Clamp((_chT - SpellChannel.LevitateAfter) / SpellChannel.RiseTime, 0, 1); u = u * u * (3 - 2 * u);
            _chLift = h * u + Mathf.Sin(_chT * 2.4f) * SpellChannel.Bob * u;
        }
        else _chLift = Mathf.MoveToward(_chLift, 0, Mathf.Max(h, .1f) / SpellChannel.LandTime * dt);   // gently back down
        if (!_chOn) return;
        // the key handling stopped (build mode, an instrument, a menu, the form): the channel cannot go on
        if (++_chIdle > 3) { ChannelFail(""); return; }
        bool captured = Input.MouseMode == Input.MouseModeEnum.Captured || BotKeys;
        string? why = Dead || Frozen ? "" : _stagger > 0 ? "staggered" : Statuses.Stunned ? "stunned" : Grabbed ? "seized" : Mounted ? "mounted"
            : Swimming || InBoat != null ? "in the water" : _rollT > 0 || _bsT > 0 ? "you dodged" : captured && Input.IsActionJustPressed(Inputs.Roll) ? "cancelled"
            : _chHadLock && (_chLock == null || !IsInstanceValid(_chLock) || _chLock.Dead) ? "the target is gone"
            : !Game.D.Skills.ContainsKey(_chId) || Skills.Get(_chId) == null ? "" : null;
        if (why != null) ChannelFail(why);
    }

    /// <summary>Movement while channelling (in place of walking): rooted, or a slow glide for spells that allow it; levitating holds the body
    /// in the air (no falling). True while a channel runs.</summary>
    bool SpellChannelMove(Vector3 dir, float moveMul, float dt, ref Vector3 v)
    {
        if (!_chOn) return false;
        float sp = _chMove ? RunSpeed * moveMul * SpellChannel.MoveMul * Statuses.SpeedMul : 0f;
        var target = dir * sp;
        v.X = Mathf.MoveToward(v.X, target.X, Accel * dt); v.Z = Mathf.MoveToward(v.Z, target.Z, Accel * dt);
        if (_chT > SpellChannel.LevitateAfter && !IsOnFloor()) v.Y = Mathf.MoveToward(v.Y, 0, 40f * dt);   // started in the air: hang there
        if (!_chMove) { var (t, has) = ChannelTarget(); var d = has ? t - GlobalPosition : Facing(); if (!has) d = new Vector3(-Mathf.Sin(Rig?.Yaw ?? _modelYaw), 0, -Mathf.Cos(Rig?.Yaw ?? _modelYaw)); if (new Vector2(d.X, d.Z).Length() > .3f) _modelYaw = Mathf.LerpAngle(_modelYaw, Util.YawTo(d.X, d.Z), 1f - Mathf.Exp(-10f * dt)); }
        return true;
    }

    /// <summary>The model's clip while channelling (from AnimateAvatar): "levitate" once risen, "channel" before; true = set.</summary>
    bool SpellChannelAnim(Avatar a, float hv)
    {
        if (!_chOn && !(_chLift > .05f && hv < .5f)) return false;
        a.Play(_chLift > .05f && a.HasClip("levitate") ? "levitate" : "channel", .25f);
        return true;
    }
}
