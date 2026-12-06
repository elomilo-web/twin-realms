using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// The hero's active skills (data/skills.json via Skills.Compute): hotbar keys 1-6, costs and cooldowns, cast or attack animation,
/// and execution per kind. Supports add auto-casting (timer, when hit, on crit) and echo. Buffs from skills feed Game.TS while they last.
/// </summary>
public partial class Player
{
    readonly Dictionary<string, float> _skillCd = new(), _skillCdMax = new(), _autoCd = new(); readonly List<string> _cdKeys = new();
    SkillCalc? _castSkill, _atkSkill; bool _castFxDone;
    public readonly List<(string id, Dictionary<string, float> mods, float t)> Buffs = new();
    // leap / dash movement
    Vector3 _moveFrom, _moveTo; float _moveT, _moveDur, _moveArc; SkillCalc? _moveSkill; float _spinLeft, _spinStep; int _spinHits;

    public float CdOf(string? id) => id != null && _skillCd.TryGetValue(id, out var v) ? v : 0;
    /// <summary>Every skill ready again (test bots).</summary>
    public void ResetCooldowns() { _skillCd.Clear(); _skillCdMax.Clear(); _autoCd.Clear(); }
    /// <summary>Dev captures: a skill shown mid-cooldown (left of max seconds).</summary>
    public void DevSetCd(string id, float left, float max) { _skillCd[id] = left; _skillCdMax[id] = max; }
    public bool Staggered => _stagger > 0; public bool Casting => _castT > 0;
    public float CdMaxOf(string? id) => id != null && _skillCdMax.TryGetValue(id, out var v) ? Mathf.Max(.01f, v) : 1;
    public bool Busy => _castT > 0 || _atkT > 0 || _moveT > 0 || _spinLeft > 0 || ChannelT > 0 || _chOn;   // _chOn: a spell channel (PlayerChannel.cs)

    static readonly HashSet<string> WeaponKinds = new() { "melee", "spin", "leap", "dash" };

    // ---------------------------------------------------------------- hold to aim / hold to charge
    /// <summary>Ground zones, strikes and leaps: hold the key to place them, release to cast.</summary>
    static bool Aimed(SkillDef k) => (k.Kind == "zone" && !k.Self) || k.Kind is "strike" or "leap" or "wall" or "trap" or "turret" or "vortex" or "blinkto";
    /// <summary>Projectiles and chain spells: hold the key to charge, release to fire (stronger the longer, up to ChargeTime).</summary>
    static bool Charged(SkillDef k) => k.Kind is "projectile" or "chain";
    const float ChargeTime = 1f, TapTime = .15f;
    int _holdSlot = -1; float _holdT; MeshInstance3D? _aimDisc; Vector3 _aimAt;
    /// <summary>For the HUD: 0..1 while a spell charges, -1 otherwise.</summary>
    public float ChargeFrac => _chOn ? _chFrac : _holdSlot >= 0 && _aimDisc == null && !SpellChannel.Can(Skills.Get(Game.D.Bar[_holdSlot])) ? Mathf.Clamp(_holdT / ChargeTime, 0, 1) : -1f;   // a channelled spell shows its channel (PlayerChannel.cs)
    public string ChargeName => _holdSlot >= 0 ? Skills.Get(Game.D.Bar[_holdSlot])?.Name ?? "" : "";

    /// <summary>Skill key handling for one frame: press starts aiming or charging (or casts at once), release casts.</summary>
    void SkillKeys(bool captured, float dt)
    {
        if (_holdSlot >= 0)
        {
            string act = "spell" + (_holdSlot + 1); var hk = Skills.Get(Game.D.Bar[_holdSlot]);
            if (hk == null || Dead || !captured) { ChannelFail(""); EndHold(); return; }
            _holdT += dt;
            if (_aimDisc != null) { _aimAt = AimGround(hk); _aimDisc.GlobalPosition = _aimAt + Vector3.Up * .08f; }
            if (ChannelHold(hk, act, dt)) return;   // spells: the hold channels them (and still aims ground spells); PlayerChannel.cs
            if (!Input.IsActionPressed(act))
            {
                int s = _holdSlot; bool aimed = _aimDisc != null; float ch = _holdT < TapTime ? 0 : Mathf.Clamp(_holdT / ChargeTime, 0, 1); var at = _aimAt;
                EndHold(); TryCast(s, aimed ? at : null, aimed ? 0 : ch);
            }
            return;
        }
        for (int i = 0; i < 6; i++)
        {
            if (!captured || !Input.IsActionJustPressed("spell" + (i + 1))) continue;
            var id = i < Game.D.Bar.Length ? Game.D.Bar[i] : null; var k = string.IsNullOrEmpty(id) ? null : Skills.Get(id);
            if (k == null || !Game.D.Skills.ContainsKey(id!) || (!Aimed(k) && !Charged(k) && !SpellChannel.Can(k)) || !CanCast(id!, true)) { TryCast(i); continue; }
            _holdSlot = i; _holdT = 0;
            if (Aimed(k))
            {
                // the preview: the spell's real radius on the ground, in its damage colour
                var c = Skills.Compute(id!); float r = Mathf.Max(1.2f, k.Kind == "leap" ? c.Radius : c.Radius); var col = Dmg.TypeColor(c.Type);
                var mat = new StandardMaterial3D { AlbedoColor = new Color(col.Darkened(.15f), .3f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, NoDepthTest = false };
                _aimDisc = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = r, BottomRadius = r, Height = .05f, RadialSegments = 40 }, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                _aimDisc.AddChild(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = r * .94f, OuterRadius = r, Rings = 48, RingSegments = 3 }, Position = Vector3.Up * .03f, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(col.Lightened(.4f), 1f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add } });
                Game.Root!.AddChild(_aimDisc); _aimAt = AimGround(k); _aimDisc.GlobalPosition = _aimAt + Vector3.Up * .08f;
            }
            break;
        }
    }
    void EndHold() { _holdSlot = -1; _holdT = 0; if (_aimDisc != null && IsInstanceValid(_aimDisc)) _aimDisc.QueueFree(); _aimDisc = null; }
    /// <summary>The ground point under the crosshair, pulled in to the skill's range.</summary>
    Vector3 AimGround(SkillDef k)
    {
        float range = k.Kind is "leap" or "blinkto" or "trap" or "turret" ? k.Range : k.Kind == "strike" ? 45f : 40f;
        var p = AimPoint(range + 10f).point; var d = p - GlobalPosition; d.Y = 0; bool cut = d.Length() > range;
        if (cut) d = d.Normalized() * range;
        var q = GlobalPosition + d; if (!cut && Mathf.Abs(p.Y - GlobalPosition.Y) < 12f) q.Y = p.Y + .3f; else q.Y += .5f;   // the aimed spot's own height (a ledge, a cave floor), else the hero's
        return Ground(q);
    }
    /// <summary>The checks TryCast makes before paying, without paying (quiet = no messages for "not ready").</summary>
    bool CanCast(string id, bool quiet)
    {
        if (Dead || Busy || _rollT > 0 || _stagger > 0 || Mounted || CdOf(id) > 0) return false;
        var c = Skills.Compute(id); if (!WeaponTagOk(c.Def, out _)) return false;   // "bow" / "dual" tags (PlayerDual.cs)
        return Affords(Mp, c.Mp) && Affords(St, c.St);
    }
    /// <summary>One rule for "enough mana/stamina", the same as the numbers the player sees: costs and pools are shown rounded
    /// ({0:0}), so a pool that reads at least the shown cost can pay it (a 120.4 cost showed "120" while 120.2 mana was refused).
    /// The HUD's greyed hotbar slot uses this too (Hud.cs). The pool never goes below zero when it pays.</summary>
    public static bool Affords(float have, float cost) => cost <= 0 || Mathf.Round(have) >= Mathf.Round(cost);
    /// <summary>Pays a cost checked with Affords (never below zero).</summary>
    void PayMp(float cost) => Mp = Mathf.Max(0, Mp - cost);

    void TryCast(int slot, Vector3? at = null, float charge = 0)
    {
        var D = Game.D; if (slot >= D.Bar.Length) return; var id = D.Bar[slot];        if (string.IsNullOrEmpty(id) || !D.Skills.ContainsKey(id) || Skills.Get(id) == null) { Ui.Note($"No skill on key {Inputs.KeyOf("spell" + (slot + 1))}. Press {Inputs.KeyOf(Inputs.SkillsUi)} to set one.", new Color(.7f, .8f, 1)); return; }
        CastSkill(id, at, charge);
    }

    /// <summary>Casts a learned skill by id, on the hotbar or not (hotbar keys and macros). quiet = no "not enough mana" notes.
    /// True when the skill went into its wind-up (paid, on cooldown).</summary>
    bool CastSkill(string id, Vector3? at = null, float charge = 0, bool quiet = false)
    {
        var D = Game.D; if (!D.Skills.ContainsKey(id) || Skills.Get(id) == null) return false;
        if (Dead || Busy || _rollT > 0 || _stagger > 0) return false;
        if (Mounted) { if (!quiet) Ui.Note("You cannot use skills while mounted", new Color(0.7f, 0.8f, 1)); return false; }
        if (CdOf(id) > 0) return false;
        var c = Skills.Compute(id); var k = c.Def;
        c.At = at;
        if (charge > 0)
        {   // empowered: up to +80% damage, +30% area, faster and bigger, for up to 25% more mana
            c.Charge = charge; c.Dmg *= 1 + .8f * charge; c.Radius *= 1 + .3f * charge; c.Speed *= 1 + .2f * charge; c.Mp *= 1 + .25f * charge;
            if (charge >= .999f) FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.3f, 0), "Empowered", new Color(1f, .82f, .4f), .6f);
        }
        if (!WeaponTagOk(k, out var tagWhy)) { if (!quiet) Ui.Note(tagWhy, new Color(1, .6f, .5f)); return false; }   // "bow" needs a bow or crossbow, "dual" a weapon in each hand (PlayerDual.cs)
        if (k.Kind == "resurrect") { TryResurrect(id, c); return true; }   // a channel, not a cast (PlayerDowned.cs)
        if (!PayCast(id, c, quiet ? CastPath.Macro : CastPath.Hotbar, quiet)) return false;
        PendCast(id, c.Mp, c.St);
        if (Proficiency.IsSpell(k)) RuneEvent("spell");   // "when you cast a spell" trigger runes (TriggerRunes.cs)
        FaceAim();
        if (WeaponKinds.Contains(k.Kind) && !W.Ranged)
        {
            // weapon skills reuse the weapon's power swing as the body motion; the skill fires at its impact frame
            _atk = k.Kind == "spin" ? W.Combo[^1] : W.Power; _atkPower = true; _atkDur = Mathf.Max(.25f, c.Cast); _atkT = _atkDur; _hitDone = false; _atkSkill = c; _spinBase = _modelYaw; _atkSerial++;
        }
        else { _castSkill = c; _castT = _castDur = Mathf.Max(.12f, c.Cast); _atkT = 0; _fired = false; _castSerial++; CastFx(c, MuzzlePos()); _castFxDone = true; }   // spells gather during the wind-up
        Sfx.Play(k.Type == "physical" ? "swing" : k.Type == "frost" ? "ice" : k.Type == "lightning" ? "zap" : "fire");
        return true;
    }
    void StartCd(string id, float cd) { _skillCd[id] = cd; _skillCdMax[id] = cd; }

    // ---------------------------------------------------------------- the one cast gate (focus F-01)
    /// <summary>How a skill was set off. Hotbar, Macro and Auto are ROOT casts: they pass the gate (cooldown, mana, stamina) and start
    /// the skill's cooldown. Echo / Resonance repeats, crafted-spell chain sections and weapon-skill impacts are PART of a root cast that
    /// already paid: rule (documented in .devloop/systems/stats.md): they cost nothing and start no new cooldown, and they only exist
    /// because the root cast went off, so the skill is always on cooldown when they happen.</summary>
    public enum CastPath { Hotbar, Macro, Auto, Echo, Chain, Combo, Channel }
    /// <summary>Echo / Resonance rule (F-01): each repeat restarts the skill's cooldown, so the skill is ready a full cooldown after its
    /// LAST repeat (short-cooldown skills used to come back while their echoes were still firing: free extra casts). The cooldown bar
    /// shows the restarted value.</summary>
    void RestartCd(string id, float cd) { if (cd <= 0) return; _skillCd[RootSkill(id)] = cd; _skillCdMax[RootSkill(id)] = cd; }
    static string RootSkill(string id) => Spellcraft.IsSectionId(id) ? Spellcraft.RootOf(id) : id;
    public static bool LogCasts = System.Array.IndexOf(OS.GetCmdlineUserArgs(), "--log-casts") >= 0;
    /// <summary>The single cooldown/resource gate for root casts. False (nothing paid) when on cooldown or short of mana/stamina.</summary>
    bool PayCast(string id, SkillCalc c, CastPath path, bool quiet)
    {
        if (CdOf(id) > 0) { LogCast(path, id, "blocked: on cooldown"); return false; }
        if (!Affords(Mp, c.Mp)) { if (!quiet) Ui.Note($"Not enough mana ({Mp:0}/{c.Mp:0})", new Color(0.4f, 0.65f, 1f)); LogCast(path, id, $"blocked: mana {Mp:0.0}/{c.Mp:0.0}"); return false; }
        if (!Affords(St, c.St)) { if (!quiet) Ui.Note($"Not enough stamina ({St:0}/{c.St:0})", new Color(0.6f, 0.9f, .7f)); LogCast(path, id, $"blocked: stamina {St:0.0}/{c.St:0.0}"); return false; }
        PayMp(c.Mp); if (c.St > 0) UseStamina(c.St); StartCd(id, c.Cd);
        LogCast(path, id, $"paid {c.Mp:0} mp {c.St:0} st, cooldown {c.Cd:0.00}s started");
        return true;
    }
    /// <summary>Test hooks (DevCapture "castpaths"): a macro-style cast and a cooldown reset.</summary>
    public bool DebugCast(string id) => CastSkill(id, null, 0, true);
    public void DebugClearCd(string id) { _skillCd[id] = 0; _autoCd[id] = 0; }
    /// <summary>Logs a cast on any path (root or part of a root cast) with the skill's cooldown state.</summary>
    public void LogCast(CastPath path, string id, string what)
    {
        if (!LogCasts) return;
        GD.Print($"[CAST] {path,-7} {id,-18} {what}  (cooldown left {CdOf(id):0.00}s)");
    }

    // A skill pays its cost and starts its cooldown when the key is pressed, but only counts once it actually goes off (the end of the
    // wind-up for spells, the impact frame for weapon skills). If it is cut short first (a stagger, death, a teleport), the cost comes back
    // and the cooldown is cleared: a skill that did not cast is not on cooldown.
    string? _pendId; float _pendMp, _pendSt;
    void PendCast(string id, float mp, float st) { _pendId = id; _pendMp = mp; _pendSt = st; }
    void CastWentOff() { _pendId = null; }
    /// <summary>Stops a spell wind-up or weapon skill in progress; a skill that had not gone off yet is refunded and leaves no cooldown.</summary>
    public void CancelCast()
    {
        if (_pendId != null)
        {
            Mp = Mathf.Min(Game.D.MaxMp(), Mp + _pendMp); St = Mathf.Min(Game.D.MaxSt(), St + _pendSt);
            _skillCd[_pendId] = 0; _skillCdMax[_pendId] = 0; _pendId = null; Game.Notify();
        }
        _castT = 0; _castSkill = null; _atkSkill = null; _fired = true;
        // a whirlwind cut short ends with it: its timer only ran while _atkSkill was set, so a stagger mid-spin used to leave it
        // stuck above zero, the hero "busy" for good, and every skill locked until the game was restarted
        _spinLeft = 0; _spinHits = 0;
    }
    /// <summary>Clears every action in progress (respawn, revive, teleport): nothing carries over to lock the skills afterwards.</summary>
    public void ResetActions()
    {
        CancelCast(); CancelChannel(); ChannelFail(""); _atkT = 0; _recT = 0; _recPending = 0; _hasQueue = false; _heavyT = 0;
        _moveT = 0; _moveSkill = null; _rushTgt = null; _busyT = 0; EndHold();
    }
    float _busyT;
    /// <summary>A last safety net: the hero has been "busy" far longer than any skill lasts (and is not channelling), so something
    /// got stuck. Clear it rather than leave the skills locked.</summary>
    void BusyWatchdog(float dt)
    {
        _busyT = Busy && ChannelT <= 0 && !_chOn ? _busyT + dt : 0;   // (a spell channel ends itself: PlayerChannel.cs)
        if (_busyT < 6f) return;
        Flag.Event($"stuck busy cleared: castT {_castT:0.0} atkT {_atkT:0.0} moveT {_moveT:0.0} spin {_spinLeft:0.0}");
        GD.PrintErr($"[PLAYER] stuck busy cleared (castT {_castT:0.0} atkT {_atkT:0.0} moveT {_moveT:0.0} spin {_spinLeft:0.0})");
        ResetActions();
    }
    void FaceAim()
    {
        if (Targeting.Aim is Enemy t && IsInstanceValid(t)) { var d = t.GlobalPosition - GlobalPosition; _modelYaw = Util.YawTo(d.X, d.Z); }
        else _modelYaw = Rig?.Yaw ?? _modelYaw;
    }

    /// <summary>Per-frame skill upkeep: cooldowns, buffs, auto-cast timers, leap/dash movement and whirlwind spins. Returns true when movement is scripted this frame.</summary>
    bool SkillTick(float dt)
    {
        Statuses.Block ??= ImmuneTo; ExtraTick(dt);   // immunities, shields and heals over time (PlayerSkillsExtra.cs)
        BusyWatchdog(dt); RuneTick(dt);   // trigger runes: low health / mana and the combat timer (TriggerRunes.cs)
        if (_spinLeft > 0 && _atkSkill == null) _spinLeft = 0;            // a spin with no skill behind it is over
        if (_moveT > 0 && _moveSkill == null) _moveT = 0;                 // so is a leap or dash with none
        _cdKeys.Clear(); foreach (var k in _skillCd.Keys) _cdKeys.Add(k); foreach (var k in _cdKeys) _skillCd[k] = Mathf.Max(0, _skillCd[k] - dt);   // reused key list: no allocation per frame
        _cdKeys.Clear(); foreach (var k in _autoCd.Keys) _cdKeys.Add(k); foreach (var k in _cdKeys) _autoCd[k] = Mathf.Max(0, _autoCd[k] - dt);
        ClassTick(dt);   // 2026-12-06 class resource, forms, minions (PlayerSkillsClass.cs)
        bool changed = false;
        for (int i = Buffs.Count - 1; i >= 0; i--) { var b = Buffs[i]; b.t -= dt; Buffs[i] = b; if (b.t <= 0) { Buffs.RemoveAt(i); changed = true; } }
        if (changed) Game.RecalcTree();
        // auto-cast on a timer while foes are near
        foreach (var id in Game.D.Bar)
        {
            if (string.IsNullOrEmpty(id) || !Game.D.Skills.ContainsKey(id)) continue; var st = Game.D.Skills[id]; if (!st.Sup.Exists(s => Skills.Sup(s)?.Auto == "timer")) continue;
            if (_autoCd.GetValueOrDefault(id) > 0 || CdOf(id) > 0 || NearestFoe(18f) == null) continue;   // F-01: not every frame while on cooldown
            AutoFire(id, "timer");
        }
        if (_spinLeft > 0 && _atkSkill != null)
        {
            // whirlwind: hits all around once per turn
            _spinLeft -= dt; _modelYaw += dt * Mathf.Tau * 2.2f; _spinStep -= dt;
            if (_spinStep <= 0 && _spinHits > 0) { _spinStep = _atkSkill.SpinStep; _spinHits--; AreaHit(_atkSkill, GlobalPosition, _atkSkill.Radius, 1f, true); SpellStyles.Nova(GlobalPosition, _atkSkill.Radius, _atkSkill.Type, SpellStyles.PowerOf(_atkSkill) * .7f); }
            if (_spinLeft <= 0) _atkSkill = null;
        }
        if (_moveT > 0 && _moveSkill != null)
        {
            _moveT -= dt; float t = 1 - Mathf.Max(0, _moveT) / _moveDur;
            var p = _moveFrom.Lerp(_moveTo, t) + Vector3.Up * Mathf.Sin(t * Mathf.Pi) * _moveArc;
            GlobalPosition = SafeSpot(GlobalPosition, p); Velocity = Vector3.Zero; _inv = Mathf.Max(_inv, .05f);   // a rush or leap stops at a wall instead of passing into it
            if (_moveSkill.Def.Kind == "rush") AfterimageTick(dt);   // a trail of fading copies of the hero
            if (_moveT <= 0) { var c = _moveSkill; _moveSkill = null; Land(c); }
            return true;
        }
        return false;
    }

    Enemy? NearestFoe(float r, Vector3? at = null, HashSet<Enemy>? skip = null)
    {
        Enemy? best = null; float bd = r; var o = at ?? GlobalPosition;
        foreach (var n in Enemy.All)
            if (n is Enemy e && !e.Dead && e.Active && !e.Def.Flee && (skip == null || !skip.Contains(e))) { float d = (e.GlobalPosition - o).Length(); if (d < bd) { bd = d; best = e; } }
        return best;
    }

    /// <summary>Support-driven casting with no animation (Arcane Loop, Retaliation, Critical Trigger). Pays the cost; has its own short cooldown.</summary>
    public void AutoFire(string id, string trigger)
    {
        if (Dead || !Game.D.Skills.TryGetValue(id, out var st)) return;
        if (!st.Sup.Exists(s => Skills.Sup(s)?.Auto == trigger) || _autoCd.GetValueOrDefault(id) > 0) return;
        var c = Skills.Compute(id);
        if (!WeaponTagOk(c.Def, out _)) return;
        // F-01: auto-casts used to pay only their own short timer and never touched the skill's cooldown, so an Arcane Loop /
        // Retaliation skill (often with Echo/Resonance) fired every few seconds and the key stayed ready. Now they go through
        // the same gate as the hotbar: off cooldown only, and they start the full cooldown.
        if (!PayCast(id, c, CastPath.Auto, true)) return;
        _autoCd[id] = Mathf.Max(.5f, c.AutoCd);
        var foe = NearestFoe(25f); if (foe != null) { var d = foe.GlobalPosition - GlobalPosition; _modelYaw = Util.YawTo(d.X, d.Z); }
        if (c.Def.Kind is "leap" or "dash") { Slam(c, GlobalPosition, 1f); return; }   // movement skills never move you by themselves: they slam where you stand
        Execute(c, foe);
    }
    void TriggerAuto(string trigger) { foreach (var id in Game.D.Bar) if (!string.IsNullOrEmpty(id)) AutoFire(id, trigger); RuneEvent(trigger); }   // "hit" / "crit": also the worn trigger runes (TriggerRunes.cs)

    // ---------------------------------------------------------------- execution
    (Vector3 pt, Enemy? e) Aim(float range, Enemy? forced = null)
    {
        if (forced != null && IsInstanceValid(forced)) return (forced.GlobalPosition + Vector3.Up * forced.HeightM() * .5f, forced);
        return AimPoint(range);
    }
    /// <summary>The floor under p near p's own height (blocks, caves, dungeons; SkillGround). Pass p at the height it should look from (the hero's feet, an aim point).</summary>
    Vector3 Ground(Vector3 p) { if (Dungeon.Active) return new Vector3(p.X, GlobalPosition.Y, p.Z); return SkillGround.At(p); }
    bool Crit(SkillCalc c) => c.Def.Crit || GD.Randf() < Game.D.CritChance() + c.CritC / 100f;

    void Execute(SkillCalc c, Enemy? forced = null, bool echo = false)
    {
        using var _prof = Prof.Scope(Prof.PlayerCast);   // frame profiler part: one spell's effect made (Prof.cs)
        if (!echo) ClassOnCast(c);   // 2026-12-06: class resource gained / spent, the Elementalist stance's element (PlayerSkillsClass.cs)
        var k = c.Def; var origin = MuzzlePos(); var col = Dmg.TypeColor(c.Type);
        SpellStyles.Note(c);   // F-12: impacts and beams of this skill look up its power
        if (!_castFxDone) CastFx(c, origin); _castFxDone = false;   // weapon skills and auto-casts: the cast animation plays at the impact
        _fuAt = null; _fuDelay = 0;   // where (and when) a crafted spell's second section goes off; the kinds below set it (PlayerSpellcraft.cs)
        bool zoned = false;   // F-13: section I became a lingering zone (it sets off the later sections itself, on each tick)
        switch (k.Kind)
        {
            case "projectile":
            {
                var (t, _) = Aim(80f, forced); var dir = (t - origin).Normalized();
                int n = Mathf.Max(1, c.Count); float spread = Mathf.DegToRad(c.Spread > 0 ? c.Spread : n > 1 ? 10f * (n - 1) : 0);
                for (int i = 0; i < n; i++)
                {
                    float a = spread >= Mathf.Tau - .01f ? i * Mathf.Tau / n : n > 1 ? (i / (float)(n - 1) - .5f) * spread : 0;
                    var d = dir.Rotated(Vector3.Up, a);
                    string vis = c.Type == "fire" ? "fire" : k.Arrow || (k.Scale == "weapon" && c.Type == "physical") ? "arrow" : "bolt";
                    var p = Projectile.Spawn(vis, 'p', origin, d * c.Speed + (vis == "arrow" ? Vector3.Up * .5f : Vector3.Zero), c.Dmg, 2.4f, Crit(c), false, c.Radius, c.Charge > .5f);   // empowered: drawn bigger
                    p.Calc = c; p.PierceLeft = c.Pierce; p.ChainLeft = c.Chain; p.Homing = c.Homing; p.Tint = col;
                    if (k.Then != "" && !echo) p.OnEnd = at => FollowUp(c, at);   // crafted spell: the second section bursts where it lands
                    SpellFx.SkillAttach(k.Id, "travel", p, null, 1f + .6f * c.Charge);
                    if (!echo) _chanShot?.Invoke(p);   // a full channel: a huge shot whose landing tears up the land (PlayerChannel.cs)
                }
                break;
            }
            case "nova":
            {
                if (!echo && ZoneCheck(c, 1)) { StartZone(c, Ground(GlobalPosition), 1, true); zoned = true; break; }   // F-13: section I lingers
                NovaAt(c, GlobalPosition, true);
                // more "projectiles": more novas burst in a ring around you, one after another
                for (int i = 1; i < c.Count; i++)
                {
                    float a = _modelYaw + i * Mathf.Tau / (c.Count - 1); var at = Ground(GlobalPosition + new Vector3(-Mathf.Sin(a), 0, -Mathf.Cos(a)) * c.Radius * 1.1f);
                    GetTree().CreateTimer(.14f * i).Timeout += () => { if (!Dead) NovaAt(c, at, false); };
                }
                if (c.Chain > 0) ChainFrom(c, GlobalPosition, c.Chain);
                break;
            }
            case "chain":
            {
                var (t, cur) = Aim(k.Range, forced); cur ??= NearestFoe(28f);
                if (cur == null) { Vfx.Lightning(origin, t, col); BeamFx(k.Id, origin, t); _fuAt = t; break; }
                var seen = new HashSet<Enemy>();
                int hitsN = System.Math.Max(1, c.Chain) + (k.Id == "zap" ? (int)Game.TS["chain"] : 0);
                // more "projectiles": more bolts, each starting at a foe the others have not touched
                for (int b = 0; b < Mathf.Max(1, c.Count) && cur != null; b++)
                {
                    var prev = origin; float dm = c.Dmg * (b == 0 ? 1f : .8f);
                    for (int j = 0; j < hitsN && cur != null; j++)
                    {
                        var pt = cur.GlobalPosition + new Vector3(0, cur.HeightM() * .55f, 0); Vfx.Lightning(prev, pt, col, .28f); seen.Add(cur);
                        BeamFx(k.Id, prev, pt); SpellFx.Skill(k.Id, "hit", pt);
                        cur.TakeHit(c.Hit(dm, GlobalPosition, Crit(c))); dm *= .82f; prev = pt; _fuAt = pt; cur = NearestFoe(c.Jump, cur.GlobalPosition, seen);
                    }
                    cur = NearestFoe(28f, GlobalPosition, seen);
                }
                break;
            }
            case "heal":
            {
                bool cr = Crit(c);   // critical heals restore half again as much
                float amt = Game.D.MaxHp() * c.Heal * (1 + Game.TS["healP"] / 100f) * HealIn * (cr ? 1.5f : 1f); Hp = Mathf.Min(Game.D.MaxHp(), Hp + amt); Statuses.List.RemoveAll(s => s.Def.Kind is "dot" or "slow" or "weaken");
                SpellStyles.Heal(this, SpellStyles.PowerOf(c)); FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.2f, 0), "+" + Mathf.RoundToInt(amt) + (cr ? "!" : ""), new Color(0.5f, 1f, 0.6f));
                // more "projectiles": follow-up pulses, each a third of the heal
                for (int i = 1; i < c.Count; i++)
                    GetTree().CreateTimer(.5f * i).Timeout += () =>
                    {
                        if (Dead) return; float a2 = Game.D.MaxHp() * c.Heal * (1 + Game.TS["healP"] / 100f) * HealIn / 3f; Hp = Mathf.Min(Game.D.MaxHp(), Hp + a2);
                        Vfx.Ring(GlobalPosition + Vector3.Up * .1f, 1.6f, new Color(.5f, 1f, .6f), .35f); FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.2f, 0), "+" + Mathf.RoundToInt(a2), new Color(0.5f, 1f, 0.6f), .8f);
                    };
                if (c.Burst) Burst(c, GlobalPosition);
                if (c.Chain > 0) ChainFrom(c, GlobalPosition, c.Chain);
                break;
            }
            case "zone":
            {
                var at = k.Self ? GlobalPosition : c.At ?? Ground(Aim(40f, forced).pt);
                var z = new SkillZone { Calc = c, Col = col, Rain = Spellcraft.Base(k.Id) == "rain", Follow = k.Self }; Game.Root!.AddChild(z); z.GlobalPosition = at; _fuAt = at;
                // more "projectiles": more zones around the first (they stay where they land)
                for (int i = 1; i < c.Count; i++) { var z2 = new SkillZone { Calc = c, Col = col, Rain = Spellcraft.Base(k.Id) == "rain" }; Game.Root!.AddChild(z2); z2.GlobalPosition = Ground(Around(at, i, c.Count, c.Radius * 1.7f)); }
                if (c.Chain > 0) ChainFrom(c, at, c.Chain);
                break;
            }
            case "strike":
            {
                var at = c.At ?? Ground(Aim(45f, forced).pt);
                var s = new SkillZone { Calc = c, Col = col, Strike = true }; Game.Root!.AddChild(s); s.GlobalPosition = at; _fuAt = at; _fuDelay = c.Delay + .05f;
                // more "projectiles": more strikes around the first, each a moment later
                for (int i = 1; i < c.Count; i++) { var s2 = new SkillZone { Calc = c, Col = col, Strike = true, Late = .12f * i }; Game.Root!.AddChild(s2); s2.GlobalPosition = Ground(Around(at, i, c.Count, c.Radius * 1.6f)); }
                if (c.Chain > 0) GetTree().CreateTimer(Mathf.Max(.05f, c.Delay)).Timeout += () => { if (!Dead) ChainFrom(c, at, c.Chain); };
                break;
            }
            case "melee":
            {
                var fw = new Vector3(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw)); var hit = ArcHit(c, fw, Mathf.DegToRad(Mathf.Min(180, c.Arc)), c.Range);
                // more "projectiles": the swing also sends out blade waves, half damage each
                for (int i = 1; i < c.Count; i++)
                {
                    float a = c.Count > 2 ? ((i - 1) / (float)(c.Count - 2) - .5f) * .7f : 0; var dv = fw.Rotated(Vector3.Up, a);
                    var p = Projectile.Spawn("bolt", 'p', GlobalPosition + Vector3.Up * 1.1f + dv * .8f, dv * 26f, c.Dmg * .5f, 1.1f, Crit(c), false, 0f, false);
                    p.Calc = c; p.PierceLeft = 2; p.Tint = c.Type == "physical" ? W.Trail : col;
                }
                if (hit != null) SpellFx.Skill(k.Id, "hit", hit.GlobalPosition + Vector3.Up * hit.HeightM() * .55f);
                var front = GlobalPosition + fw * Mathf.Min(c.Range * .5f, 2.5f); _fuAt = hit != null ? hit.GlobalPosition : Ground(front);
                SpellFx.Skill(k.Id, "ground", front, FxFit(k.Id, "ground", c.Range * .6f)); SpellFx.Skill(k.Id, "after", front, FxFit(k.Id, "after", c.Range * .6f));
                if (c.Chain > 0 && hit != null)
                {
                    // arcs jump from the struck foe to the next ones
                    var seen = new HashSet<Enemy> { hit }; var prev = hit.GlobalPosition + Vector3.Up; var cur = NearestFoe(c.Jump, hit.GlobalPosition, seen);
                    for (int j = 0; j < c.Chain && cur != null; j++) { var pt = cur.GlobalPosition + Vector3.Up; Vfx.Lightning(prev, pt, col, .25f); cur.TakeHit(c.Hit(c.Dmg * .6f, GlobalPosition, false)); seen.Add(cur); prev = pt; cur = NearestFoe(c.Jump, cur.GlobalPosition, seen); }
                }
                break;
            }
            case "spin":
                _spinLeft = c.SpinStep * c.Count + .05f; _spinStep = 0; _spinHits = c.Count; _atkSkill = c;
                SpellFx.SkillAttach(k.Id, "ground", this, Vector3.Up * .06f, FxFit(k.Id, "ground", c.Radius), _spinLeft);
                if (c.Chain > 0) ChainFrom(c, GlobalPosition, c.Chain);
                break;
            case "leap":
            {
                var target = forced ?? Targeting.Aim; var to = c.At ?? (target != null && IsInstanceValid(target) ? target.GlobalPosition : Aim(c.Range).pt);
                var d = to - GlobalPosition; d.Y = 0; if (d.Length() > c.Range) d = d.Normalized() * c.Range; if (d.Length() > 1.4f) d -= d.Normalized() * 1.2f;
                _moveFrom = GlobalPosition; _moveTo = Ground(GlobalPosition + d) + Vector3.Up * .1f; _moveDur = .45f * c.MoveMul; _moveT = _moveDur; _moveArc = 2.6f; _moveSkill = c; break;
            }
            case "dash":
            {
                var target = forced ?? Targeting.Aim ?? (k.Behind ? NearestFoe(c.Range) : null);
                if (k.Behind && target != null && IsInstanceValid(target))
                {
                    // shadow step: appear behind the target facing it, then strike with a guaranteed crit
                    var back = new Vector3(Mathf.Sin(target.Rotation.Y), 0, Mathf.Cos(target.Rotation.Y)); var to = target.GlobalPosition + back * (target.Def.R + 1.1f);
                    Vfx.Sparks(GlobalPosition + Vector3.Up, Ramp(new Color(.6f, .3f, 1f)), 24, 3, .5f, .6f, 1f, true, 180f, null, .3f, "twirl");
                    GlobalPosition = SafeSpot(GlobalPosition + Vector3.Up * .2f, Ground(to) + Vector3.Up * .2f); ResetPhysicsInterpolation(); var dd = target.GlobalPosition - GlobalPosition; _modelYaw = Util.YawTo(dd.X, dd.Z);
                    Vfx.Sparks(GlobalPosition + Vector3.Up, Ramp(new Color(.6f, .3f, 1f)), 24, 3, .5f, .6f, 1f, true, 180f, null, .3f, "twirl");
                    target.TakeHit(c.Hit(c.Dmg, GlobalPosition, true)); Rig?.Shake(.15f); _fuAt = target.GlobalPosition;
                    SpellFx.Skill(k.Id, "hit", target.GlobalPosition + Vector3.Up * target.HeightM() * .55f);
                    // more "projectiles": shadow copies strike the target again for half; echoes strike again in full; chains leap from it
                    var tg = target;
                    for (int i = 1; i < c.Count; i++) GetTree().CreateTimer(.12f * i).Timeout += () => { if (IsInstanceValid(tg) && !tg.Dead) { tg.TakeHit(c.Hit(c.Dmg * .5f, GlobalPosition, Crit(c))); Vfx.Sparks(tg.GlobalPosition + Vector3.Up, Ramp(new Color(.6f, .3f, 1f)), 10, 2, .3f, .45f, 1f, true, 180f, null, .1f, "twirl"); } };
                    if (c.Echo > 0 && !echo) GetTree().CreateTimer(.3f).Timeout += () => { if (IsInstanceValid(tg) && !tg.Dead) tg.TakeHit(c.Hit(c.Dmg, GlobalPosition, Crit(c))); };
                    if (c.Chain > 0) ChainFrom(c, target.GlobalPosition, c.Chain);
                }
                else
                {
                    var fw = new Vector3(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw));
                    _moveFrom = GlobalPosition; _moveTo = Ground(GlobalPosition + fw * c.Range) + Vector3.Up * .1f; _moveDur = .22f * c.MoveMul; _moveT = _moveDur; _moveArc = .15f; _moveSkill = c;
                }
                break;
            }
            case "buff":
            {
                Buffs.RemoveAll(b => b.id == k.Id); Buffs.Add((k.Id, new Dictionary<string, float>(k.Buff), c.Dur * BuffDurMul)); Game.RecalcTree();   // (A-14: Wisdom lengthens buffs)
                SpellStyles.Buff(this, c.Type, SpellStyles.PowerOf(c), SpellStyles.BuffColor(k));
                if (c.Radius > 0) SpellStyles.Nova(GlobalPosition, Mathf.Max(3, c.Radius), c.Type, .8f);
                SpellFx.Skill(k.Id, "ground", GlobalPosition, FxFit(k.Id, "ground", Mathf.Max(3, c.Radius)));
                FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.4f, 0), k.Name, new Color(1, .85f, .45f));
                // a war cry's ring carries only its statuses, unless on-hit modifiers make it a real burst; buffs without a ring get one then
                if (k.Taunt > 0) TauntAround(c);   // before the ring: a taunted foe turns on us before it is struck
                if (c.Radius > 0) AreaHit(c, GlobalPosition, c.Radius, c.Burst ? 1f : 0f);
                else if (c.Burst) Burst(c, GlobalPosition);
                if (c.Chain > 0) ChainFrom(c, GlobalPosition, c.Chain);
                break;
            }
            default: ExecuteExtra(c, forced, echo); break;   // the newer kinds (PlayerSkillsExtra.cs)
        }
        if (!echo && !zoned && k.Then != "" && !(k.Kind is "projectile" or "leap" or "rush" || (k.Kind == "dash" && _fuAt == null)))   // those go off where they land (Projectile.OnEnd, Land)
            FollowUp(c, _fuAt ?? c.At ?? (SelfKinds.Contains(k.Kind) ? GlobalPosition : Ground(Aim(40f, forced).pt)), _fuDelay);
        if (!echo && k.X.TryGetValue("hpCost", out var hpCost)) { float lose = Game.D.MaxHp() * hpCost; Hp = Mathf.Max(1, Hp - lose); FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.1f, 0), "-" + Mathf.RoundToInt(lose), new Color(.9f, .2f, .25f), .8f); }   // blood magic
        if (!echo)
        {
            // modifiers that pay back on use: health and a share of the cost
            if (c.SelfHeal > 0) { float amt = Game.D.MaxHp() * c.SelfHeal / 100f; Hp = Mathf.Min(Game.D.MaxHp(), Hp + amt); FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.1f, 0), "+" + Mathf.RoundToInt(amt), new Color(.5f, 1f, .6f), .8f); }
            if (c.ManaBack > 0) { Mp = Mathf.Min(Game.D.MaxMp(), Mp + c.Mp * c.ManaBack / 100f); St = Mathf.Min(Game.D.MaxSt(), St + c.St * c.ManaBack / 100f); }
            // echoes stack: each one repeats the skill once more, .3 s apart
            // (leaps and dashes echo when they land, see Land; heals heal again; buffs renew and ring again)
            if (c.Echo > 0 && k.Kind is not ("leap" or "dash"))
                for (int i = 1; i <= Mathf.Min(c.Echo, 3); i++) { int n = i; GetTree().CreateTimer(.3f * i).Timeout += () => { if (Dead) return; RestartCd(c.Def.Id, c.Cd); LogCast(CastPath.Echo, c.Def.Id, $"repeat {n}/{Mathf.Min(c.Echo, 3)}: no cost, cooldown restarted ({c.Cd:0.00}s)"); Execute(c, forced, true); }; }
        }
    }
    static Gradient Ramp(Color c) { var g = new Gradient(); g.SetColor(0, Colors.White); g.SetColor(1, new Color(c, 0)); return g; }

    // ---------------------------------------------------------------- flipbook animations (SpellFx, data/spellfx.json)
    /// <summary>Scale that makes a skill's animation for a moment cover a circle of radius r (1 when it has none).</summary>
    static float FxFit(string id, string moment, float r) { float s = SpellFx.SizeOf(SpellFx.For(id, moment)); return s > 0 && r > 0 ? 2f * r / s : 1f; }
    /// <summary>The "cast" moment: auras and heals follow the hero, slashes and thrusts appear in front, spells at the casting hand.</summary>
    void CastFx(SkillCalc c, Vector3 origin)
    {
        var k = c.Def; if (SpellFx.For(k.Id, "cast") == "") return;
        if (k.Kind is "buff" or "heal" or "zone") { SpellFx.SkillAttach(k.Id, "cast", this, Vector3.Up * 1.1f, 1f, c.Dur > 0 ? c.Dur : 1.5f); return; }
        var fw = new Vector3(-Mathf.Sin(_modelYaw), 0, -Mathf.Cos(_modelYaw));
        bool front = k.Kind == "melee" || (k.Kind == "dash" && !k.Behind);
        SpellFx.Skill(k.Id, "cast", front ? GlobalPosition + fw * 1.3f + Vector3.Up * 1.1f : k.Kind is "leap" or "dash" ? GlobalPosition + Vector3.Up * .6f : origin);
    }
    /// <summary>A beam segment; looping beams (drain) are cut short so they do not linger.</summary>
    static void BeamFx(string id, Vector3 a, Vector3 b)
    {
        SpellStyles.BeamFor(id, a, b, .32f);   // F-12: the element's ribbon on every segment
        string n = SpellFx.For(id, "beam"); if (n == "") return;
        var s = SpellFx.Beam(n, a, b); if (s != null && s.Loop) s.Life = .35f;
    }

    /// <summary>Damage everything within r of a point (mul 0 = statuses only, as for war cries). fx: play the skill's "hit" animation on each foe struck.</summary>
    /// <summary>Taunt: every foe in the skill's radius turns on us for its duration; strength = the skill's resolved power (rank, modifiers, level).</summary>
    void TauntAround(SkillCalc c)
    {
        float str = c.Dmg * c.Def.Taunt, dur = Mathf.Max(1f, c.Dur); int n = 0;
        foreach (var node in Enemy.All)
            if (node is Enemy e && !e.Dead && e.Active && !e.Def.Flee && new Vector2(e.GlobalPosition.X - GlobalPosition.X, e.GlobalPosition.Z - GlobalPosition.Z).Length() < c.Radius && e.Taunt(Net.MyId, str, dur)) n++;
        Vfx.Ring(GlobalPosition + Vector3.Up * .2f, c.Radius, new Color(1f, .6f, .3f), .6f);
        if (n > 0) FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.6f, 0), $"Taunted {n}", new Color(1f, .75f, .35f), .6f);
    }
    void AreaHit(SkillCalc c, Vector3 at, float r, float mul, bool fx = false)
    {
        foreach (var n in Enemy.All)
            if (n is Enemy e && !e.Dead && e.Active && new Vector2(e.GlobalPosition.X - at.X, e.GlobalPosition.Z - at.Z).Length() - e.Def.R * e.ScaleF() < r && Mathf.Abs(e.GlobalPosition.Y - at.Y) < 4f)
            {
                var h = c.Hit(c.Dmg * mul, at, mul > 0 && Crit(c)); if (mul <= 0) { h.Damage = 0.01f; h.NoText = true; h.Knock = 0; }
                e.TakeHit(h);
                if (fx) SpellFx.Skill(c.Def.Id, "hit", e.GlobalPosition + Vector3.Up * e.HeightM() * .55f);
            }
        // (A-08: skills and spells no longer change blocks; blocks are only mined)
        if (mul > 0) CorgiWorld.Area(at, r);   // a corgi in the area (CorgiWorld.Harm)
    }
    Enemy? ArcHit(SkillCalc c, Vector3 fw, float arc, float range)
    {
        Enemy? first = null; float fd = 1e9f; int hits = 0;
        foreach (var n in Enemy.All)
        {
            if (n is not Enemy e || e.Dead || !e.Active) continue;
            var d = e.GlobalPosition - GlobalPosition; d.Y = 0; float dist = d.Length() - e.Def.R * e.ScaleF();
            if (dist > range || Mathf.Abs(e.GlobalPosition.Y - GlobalPosition.Y) > 3.5f + e.Def.R) continue;
            if (dist > .6f && arc < Mathf.Pi - .01f && Mathf.Abs(Util.AngDiff(_modelYaw, Util.YawTo(d.X, d.Z))) > arc) continue;
            bool cr = Crit(c); e.TakeHit(c.Hit(c.Dmg * (float)GD.RandRange(.9, 1.1), GlobalPosition, cr)); hits++;   // (Hit applies the crit multiplier)
            if (cr) TriggerAuto("crit");
            if (dist < fd) { fd = dist; first = e; }
        }
        if (hits > 0) { Rig?.Shake(.2f); Sfx.Play("hit"); }
        CorgiWorld.Arc(GlobalPosition, _modelYaw, arc, range);   // a corgi in the cone (CorgiWorld.Harm)
        return first;
    }
    void Land(SkillCalc c)
    {
        var at = GlobalPosition;
        if (c.Def.Then != "") FollowUp(c, Ground(at), .05f);   // crafted spell: the second section goes off where you land
        if (c.Def.Kind == "rush") { RushLand(c); return; }   // the gap closer strikes its target (PlayerSkillsExtra.cs)
        if (c.Def.Kind == "leap")
        {
            Slam(c, at, 1f); _landT = .22f;
            // more "projectiles": aftershocks ring the landing spot; an echo slams again
            for (int i = 1; i < c.Count; i++) { var p = Ground(Around(at, i, c.Count, c.Radius * 1.3f)); GetTree().CreateTimer(.1f * i).Timeout += () => { if (!Dead) Slam(c, p, .6f); }; }
            if (c.Echo > 0) GetTree().CreateTimer(.3f).Timeout += () => { if (!Dead) Slam(c, at, 1f); };
        }
        else
        {
            // lunge: everything along the dash line takes the hit; more "projectiles" are afterimages that sweep it again; an echo sweeps it in full
            var a = _moveFrom; PathHit(c, a, at, 1f);
            for (int i = 1; i < c.Count; i++) GetTree().CreateTimer(.12f * i).Timeout += () => { if (!Dead) PathHit(c, a, at, .5f); };
            if (c.Echo > 0) GetTree().CreateTimer(.3f).Timeout += () => { if (!Dead) PathHit(c, a, at, 1f); };
            Rig?.Shake(.12f);
        }
        if (c.Chain > 0) ChainFrom(c, at, c.Chain);
    }
    void Slam(SkillCalc c, Vector3 at, float mul)
    {
        float r = Mathf.Max(2.5f, c.Radius);
        AreaHit(c, at, r, mul); SpellFx.Skill(c.Def.Id, "hit", at, FxFit(c.Def.Id, "hit", r)); SpellStyles.Aoe(at, r, c.Type, SpellStyles.PowerOf(c) * mul);
        var dust = new Gradient(); dust.SetColor(0, new Color(.55f, .48f, .4f, .8f)); dust.SetColor(1, new Color(.5f, .45f, .4f, 0));
        Vfx.Sparks(at, dust, mul >= 1 ? 24 : 12, 6, .6f, .7f, -8f, false, 180f, null, .3f, "dirt");   // thrown-up earth
        if (mul >= 1) Vfx.GroundMark(at, "scorch", r * 1.3f, new Color(.12f, .1f, .08f, .7f), 2f, 2f);   // a dent in the ground
        Rig?.Shake(mul >= 1 ? .3f : .12f);
    }
    void PathHit(SkillCalc c, Vector3 a, Vector3 b, float mul)
    {
        foreach (var n in Enemy.All)
            if (n is Enemy e && !e.Dead && e.Active)
            {
                var p = e.GlobalPosition; var ab = b - a; ab.Y = 0; float t = ab.LengthSquared() > .01f ? Mathf.Clamp(new Vector3(p.X - a.X, 0, p.Z - a.Z).Dot(ab) / ab.LengthSquared(), 0, 1) : 0;
                var cp = a + ab * t; if (new Vector2(p.X - cp.X, p.Z - cp.Z).Length() < 1.6f + e.Def.R) { e.TakeHit(c.Hit(c.Dmg * mul, a, Crit(c))); SpellFx.Skill(c.Def.Id, "hit", p + Vector3.Up * e.HeightM() * .55f); }
            }
        CorgiWorld.Path(a, b, 1.6f);   // a corgi on the dash line (CorgiWorld.Harm)
        if (mul < 1) Vfx.Lightning(a + Vector3.Up, b + Vector3.Up, W.Trail, .2f);
    }

    // ---------------------------------------------------------------- stand-in effects for modifiers (see Skills.Compute)
    /// <summary>A point on a ring around a center: the i-th of n-1 extra copies (n = total count).</summary>
    Vector3 Around(Vector3 center, int i, int n, float dist) { float a = _modelYaw + i * Mathf.Tau / Mathf.Max(1, n - 1); return center + new Vector3(-Mathf.Sin(a), 0, -Mathf.Cos(a)) * dist; }
    void NovaAt(SkillCalc c, Vector3 at, bool main)
    {
        var col = Dmg.TypeColor(c.Type);
        if (c.Type == "frost") Vfx.FrostNova(at, c.Radius); else Vfx.Flash(at + Vector3.Up, col, 4f, c.Radius * 2, .5f);
        SpellStyles.Nova(at, c.Radius, c.Type, SpellStyles.PowerOf(c) * (main ? 1f : .75f));   // F-12
        SpellFx.Skill(c.Def.Id, "ground", at, FxFit(c.Def.Id, "ground", c.Radius));
        Rig?.Shake(main ? .15f : .06f); AreaHit(c, at, c.Radius, 1f, true);
    }
    /// <summary>Heals and buffs with on-hit modifiers: a burst of light around you that carries them.</summary>
    void Burst(SkillCalc c, Vector3 at)
    {
        var col = Dmg.TypeColor(c.Type); Vfx.Ring(at + Vector3.Up * .1f, c.BurstR, col, .4f); Vfx.Flash(at + Vector3.Up, col, 3f, c.BurstR * 1.6f, .35f);
        AreaHit(c, at, c.BurstR, 1f, true);
    }
    /// <summary>Chain modifiers on skills that do not chain by themselves: arcs leap from the nearest foe to the next, half damage each.</summary>
    void ChainFrom(SkillCalc c, Vector3 from, int n)
    {
        var col = Dmg.TypeColor(c.Type); var seen = new HashSet<Enemy>(); var cur = NearestFoe(Mathf.Max(c.Jump, 8f), from, seen); var prev = from + Vector3.Up;
        for (int j = 0; j < n && cur != null; j++)
        {
            var pt = cur.GlobalPosition + Vector3.Up * cur.HeightM() * .55f; Vfx.Lightning(prev, pt, col, .25f); SpellStyles.Beam(prev, pt, c.Type, SpellStyles.PowerOf(c) * .7f, .3f);
            cur.TakeHit(c.Hit(c.Dmg * .5f, from, Crit(c))); seen.Add(cur); prev = pt; cur = NearestFoe(c.Jump, cur.GlobalPosition, seen);
        }
    }

    /// <summary>Called from the attack timeline at the impact frame of a weapon skill.</summary>
    void FireWeaponSkill(SkillCalc c) { var keep = c; if (c.Def.Kind != "spin") _atkSkill = null; LogCast(CastPath.Combo, c.Def.Id, "impact frame (paid at the key press)"); Execute(keep); }
}

/// <summary>A lingering ground effect (Hex, Entangle, Consecrate, Rain of Arrows) or a delayed strike from above (Smite, Meteor).</summary>
public partial class SkillZone : Node3D
{
    public SkillCalc Calc = null!; public Color Col; public bool Strike, Rain;
    public bool Follow;   // stays on the hero (Consecrate); extra copies from modifiers stay where they land
    public float Late;    // extra strikes from modifiers land this much later
    float _t, _tick; CpuParticles3D? _fx;
    /// <summary>The zone's ground effect (F-12 SpellStyles.Linger): radius rim that drains with the time left. A strike's shows the countdown to impact.</summary>
    public LingerFx? Fx;
    readonly HashSet<Enemy> _cursed = new();
    public override void _Ready()
    {
        float r = Calc.Radius;
        Fx = SpellStyles.Linger(Vector3.Zero, r, Strike ? Mathf.Max(.1f, Calc.Delay + Late) : Mathf.Max(.2f, Calc.Dur), Calc.Type, SpellStyles.PowerOf(Calc), this);
        { float sz = SpellFx.SizeOf(SpellFx.For(Calc.Def.Id, "ground")); SpellFx.SkillAttach(Calc.Def.Id, "ground", this, Vector3.Up * .1f, sz > 0 && r > 0 ? 2f * r / sz : 1f); }
        if (!Strike && Rain)
        {
            var g = new Gradient(); g.SetColor(0, new Color(Col, 0)); g.AddPoint(.3f, new Color(Col, .8f)); g.SetColor(1, new Color(Col, 0));
            _fx = new CpuParticles3D { Amount = Rain ? 60 : 30, Lifetime = Rain ? .5f : 1.2f, EmissionShape = CpuParticles3D.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(r * .8f, .1f, r * .8f), Position = Vector3.Up * (Rain ? 9f : .2f),
                Gravity = new Vector3(0, Rain ? -60f : 1.5f, 0), Direction = Rain ? Vector3.Down : Vector3.Up, InitialVelocityMin = Rain ? 15 : .3f, InitialVelocityMax = Rain ? 20 : 1f, ColorRamp = g,
                Mesh = new QuadMesh { Size = Rain ? new Vector2(.06f, .7f) : new Vector2(.6f, .6f), Material = Vfx.SpriteMat(true, Rain ? "" : "magic") }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            if (!Rain) Vfx.Spin(_fx, "magic", 90f);   // swirling wisps rise from the zone
            AddChild(_fx);
        }
        else if (Strike && Calc.Type == "fire")
        {
            // meteor: a burning rock falls during the delay
            var rock = new MeshInstance3D { Mesh = Gfx.Boulder(2), Scale = Vector3.One * .9f, Position = new Vector3(6, 22, 6), MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(.3f, .15f, .1f), EmissionEnabled = true, Emission = new Color(1, .4f, .1f), EmissionEnergyMultiplier = 2f } };
            AddChild(rock); rock.CreateTween().TweenProperty(rock, "position", Vector3.Up * .5f, Mathf.Max(.1f, Calc.Delay + Late)).SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Quad);
        }
    }
    public override void _Process(double delta)
    {
        float dt = (float)delta; _t += dt; var p = Player.Instance;
        if (Strike)
        {
            if (_t < Calc.Delay + Late) return;
            if (Calc.Type == "fire") Vfx.Explosion(GlobalPosition + Vector3.Up * .4f, Calc.Radius);
            else { Vfx.HealPillarAt(GlobalPosition, Col, Calc.Radius); }
            var id = Calc.Def.Id; float big = SpellFx.SizeOf(SpellFx.For(id, "hit"));
            SpellFx.Skill(id, "hit", GlobalPosition + Vector3.Up * big * .4f);
            SpellStyles.Aoe(GlobalPosition, Calc.Radius, Calc.Type, SpellStyles.PowerOf(Calc)); SpellStyles.Nova(GlobalPosition, Calc.Radius * 1.3f, Calc.Type, SpellStyles.PowerOf(Calc));   // F-12
            { float sz = SpellFx.SizeOf(SpellFx.For(id, "after")); SpellFx.Skill(id, "after", GlobalPosition, sz > 0 ? 2f * Calc.Radius / sz : 1f); }
            Hit(1f); p?.Rig?.Shake(.2f); QueueFree(); return;
        }
        _tick -= dt;
        if (_tick <= 0) { _tick = Calc.Tick; Hit(1f); if (Calc.Heal > 0 && p != null && (p.GlobalPosition - GlobalPosition).Length() < Calc.Radius) p.Hp = Mathf.Min(Game.D.MaxHp(), p.Hp + Game.D.MaxHp() * Calc.Heal * (1 + Game.TS["healP"] / 100f) * Player.HealIn); }
        if (Follow && p != null) GlobalPosition = p.GlobalPosition;
        else if (Calc.Homing && _t < Calc.Dur)
        {
            // seeking modifiers: the zone drifts after the nearest foe
            Enemy? best = null; float bd = 14f;
            foreach (var n in Enemy.All) if (n is Enemy e && !e.Dead && e.Active) { float dd = new Vector2(e.GlobalPosition.X - GlobalPosition.X, e.GlobalPosition.Z - GlobalPosition.Z).Length(); if (dd < bd) { bd = dd; best = e; } }
            if (best != null && bd > .4f) { var to = best.GlobalPosition - GlobalPosition; to.Y = 0; var np = GlobalPosition + to.Normalized() * Mathf.Min(bd, 2.5f * dt); np.Y = Dungeon.Active ? GlobalPosition.Y : SkillGround.Y(np + Vector3.Up * .5f); GlobalPosition = np; }
        }
        if (_t > Calc.Dur) { if (_fx != null) _fx.Emitting = false; Fx?.Stop(); Scale = Scale.Lerp(Vector3.Zero, .2f); if (_t > Calc.Dur + .4f) QueueFree(); }
    }
    void Hit(float mul)
    {
        foreach (var n in Enemy.All)
            if (n is Enemy e && !e.Dead && e.Active && new Vector2(e.GlobalPosition.X - GlobalPosition.X, e.GlobalPosition.Z - GlobalPosition.Z).Length() - e.Def.R * e.ScaleF() < Calc.Radius && Mathf.Abs(e.GlobalPosition.Y - GlobalPosition.Y) < 4f)
            {
                bool cr = Calc.Def.Crit || GD.Randf() < Game.D.CritChance() + Calc.CritC / 100f;
                var h = Calc.Hit(Calc.Dmg * mul, GlobalPosition, cr); if (!Strike) h.Knock *= .5f; e.TakeHit(h);   // zones have no knockback of their own; knockback modifiers give them a gentle push
                if (!Strike) SpellFx.Skill(Calc.Def.Id, "hit", e.GlobalPosition + Vector3.Up * e.HeightM() * .5f, 1f, Mathf.Min(1f, Calc.Tick * 2f));
                // F-12: a harmful zone curses what stands in it (one swirl per foe per zone, for the time the zone has left)
                if (!Strike && Calc.Heal <= 0 && Calc.Type != "physical" && _cursed.Add(e)) SpellStyles.Debuff(e, Calc.Type, Calc.Dur - _t, e.HeightM());
            }
    }
}
