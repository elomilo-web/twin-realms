using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Soul Merge: the hero becomes their active pet (data/pets.json rules merge*, "_merge" explains every number).
/// A merge is an animal form (PlayerForm.cs) whose FormDef is built from the pet (FormDef.Pet): the pet's own model, scaled up a little,
/// stands where the hero stood and walks with its own gait; the pet's speed, jump and flight; Attack is the species' basic bite / claw /
/// gore and skill keys 1-4 (Heavy = 1) are the pet's four equipped skills, with the pet's stats, accuracy, cooldowns and skill tree.
/// Blows go into the merge pool (the pet's health), never the hero; an empty pool ends the merge and knocks the pet out into its cube.
/// The companion leaves the field while merged and comes back beside the hero when it ends (key, timer, empty pool, death).
/// </summary>
public static class SoulMerge
{
    /// <summary>The pose packet's form number for a merge: NetBase + the species' index (PetDb.MountIndex).</summary>
    public const int NetBase = 1000;
    /// <summary>Seconds until the next merge (counted down in PetWorld.Tick).</summary>
    public static float CdLeft, CdMax = 1;
    static float R(string k, float d) => PetDb.R(k, d);

    /// <summary>The size of the merged body against the creature's natural model: a little bigger than the companion, about hero height.</summary>
    public static float ScaleOf(string species)
    {
        var sp = PetDb.Species(species); float h = Mathf.Max(.2f, sp.NaturalH);
        return Mathf.Clamp(Mathf.Max(sp.PetScale * R("mergeUp", 1.3f), R("mergeHeight", 1.7f) / h), .15f, R("mergeScaleMax", 2.5f));
    }
    public static float PoolMax(PetState p) => Mathf.Max(p.Stats().Hp * PetDb.World("hpMul", 4) * R("mergeHpMul", 1.3f), Game.D.MaxHp() * R("mergeHpFloor", .9f));
    public static float Duration(PetState p) => Mathf.Min(R("mergeDurMax", 120), R("mergeDur", 40) + R("mergeDurPerLevel", .6f) * p.Level + R("mergeDurPerBond", .2f) * p.Bond) * Mathf.Max(.2f, 1 + PetTree.Mod(p, "mergeDurP") / 100f);
    public static float Cooldown(PetState p) => Mathf.Max(R("mergeCdMin", 20), R("mergeCd", 75) * Mathf.Max(.3f, 1 + PetTree.Mod(p, "cdP") / 100f));

    /// <summary>Why the hero cannot merge with the active pet right now (null = they can).</summary>
    public static string? Why(Player pl)
    {
        var a = PetWorld.Active;
        if (a == null) return $"No active pet. Set one active in the Pets menu ({Inputs.KeyOf(Inputs.PetsUi)}).";
        if (a.Ko()) return $"{a.Name()} is still in its cube ({a.KoT:0} s)";
        if (a.Level < R("mergeMinLevel", 1)) return $"{a.Name()} must reach level {R("mergeMinLevel", 1):0} first";
        if (CdLeft > 0) return $"Soul Merge ready in {Mathf.CeilToInt(CdLeft)} s";
        if (pl.Dead) return "Not while down";
        if (Arenas.Active) return "No Soul Merge in the arena";
        if (pl.InBoat != null) return "You cannot change shape in a boat";
        if (Player.Frozen) return "Not now";
        var o = PetWorld.Out;
        if (PetWorld.Riding) return null;   // riding it: it is right here (the ride ends as the merge begins)
        if (o == null || !GodotObject.IsInstanceValid(o) || o.Dead || !o.Visible) return $"{a.Name()} is not out with you";
        if (o.GlobalPosition.DistanceTo(pl.GlobalPosition) > R("mergeRange", 30)) return $"{a.Name()} is too far away: call it to you first";
        return null;
    }

    /// <summary>The form a pet makes: its body, speed and flight, a basic attack and its four equipped skills.</summary>
    public static FormDef FormOf(PetState p)
    {
        var sp = p.Sp(); var ms = PetDb.Mount(p.Species, p.Level, p);
        var col = sp.Elem == "physical" ? new Color(.55f, .95f, .8f) : Dmg.TypeColor(sp.Elem).Lerp(new Color(.55f, .95f, .8f), .3f);
        var f = new FormDef
        {
            Id = "pet_" + p.Id, Name = p.Name(), Kind = "animal", Body = p.Species, Col = col, Pet = p,
            Scale = ScaleOf(p.Species), Dur = Duration(p), Cd = Cooldown(p), Mp = 0, Cast = 0,
            Speed = Mathf.Clamp(ms.Speed / Mathf.Max(1f, R("mountSpeedBase", 9)), .9f, 1.5f), Jump = Mathf.Clamp(ms.Jump, 1f, 1.5f),
            Swim = true, Fly = sp.Flies, Desc = $"Soul Merge with {p.Name()}",
        };
        var def = EnemyDb.Get(p.Species);
        float reach = Mathf.Clamp(1.8f + def.R * f.Scale * .8f, 2.2f, 4.5f);
        f.Abilities.Add(Basic(sp, reach));
        foreach (var id in p.Skills) if (PetDb.Skill(id) is { } sk && f.Abilities.Count < 5) f.Abilities.Add(FromSkill(sk, reach));
        return f;
    }

    /// <summary>The species' plain attack on the Attack button: a bite, a claw, a gore... (always physical except for spirits).</summary>
    static FormAbility Basic(SpeciesDef sp, float reach)
    {
        string name = sp.Arch switch
        {
            "feline" or "bear" or "crab" or "raptor" => "Claw", "bird" => "Talons", "boar" or "deer" or "livestock" => "Gore", "horse" => "Kick",
            "golem" or "brute" or "humanoid" or "archer" => "Smash", "ghost" or "skull" or "caster" => "Soul Lash", "slime" or "fungus" => "Slam", "wasp" => "Sting",
            _ => "Bite",
        };
        string type = sp.Arch is "ghost" or "skull" or "caster" && sp.Elem != "physical" ? sp.Elem : "physical";
        return new FormAbility { Name = name, Desc = "Your basic attack (hold to keep striking).", Kind = "melee", Type = type, Range = reach, Arc = 75, Cd = R("mergeBasicCd", .55f), Power = R("mergeBasicPower", 40), Acc = 100, Knock = 1.5f };
    }

    /// <summary>One pet skill as a merge ability: melee bites, bolts, breaths (a cone), novas (all around), charges, and the pool's heal / guard / rally / roar.</summary>
    static FormAbility FromSkill(PetSkillDef sk, float reach)
    {
        var a = new FormAbility { Name = sk.Name, Desc = sk.Desc, Type = sk.Elem, Cd = Mathf.Max(.4f, sk.Cd), Power = sk.Power, Acc = sk.Acc, PetSkill = sk.Id, Dur = sk.Dur, BuffMul = sk.BuffMul, Knock = 2 };
        if (sk.Effect != "" && sk.Chance > 0) a.Status[sk.Effect] = sk.Chance;
        switch (sk.Kind)
        {
            case "heal": a.Kind = "petheal"; break;
            case "shield": a.Kind = "petguard"; break;
            case "buff": a.Kind = "petrally"; break;
            case "debuff": a.Kind = "petdebuff"; a.Radius = Mathf.Max(3f, sk.Range); a.Dur = sk.Turns; if (sk.Effect != "") a.Status[sk.Effect] = Mathf.Max(.01f, sk.Chance); break;
            default:
                switch (sk.Fx)
                {
                    case "bolt": a.Kind = "bolt"; a.Range = Mathf.Max(8f, sk.Range); a.Aoe = sk.Id == "fireball" ? 2.5f : 0; break;
                    case "breath": a.Kind = "melee"; a.Fx = "breath"; a.Range = Mathf.Max(reach, sk.Range); a.Arc = 35; break;
                    case "nova": a.Kind = "aoe"; a.Radius = Mathf.Max(2.5f, sk.Range); a.Knock = 4; break;
                    default:
                        if (sk.Id is "headbutt" or "quick_strike") { a.Kind = "pounce"; a.Range = sk.Id == "headbutt" ? 9f : 7f; a.Radius = 2f; a.Knock = sk.Id == "headbutt" ? 6f : 2f; }   // the charge / lunge
                        else { a.Kind = "melee"; a.Range = Mathf.Max(reach, sk.Range); a.Arc = 75; }
                        break;
                }
                break;
        }
        return a;
    }
}

public partial class Player
{
    /// <summary>The merge pool: the pet's health, which takes the blows while merged.</summary>
    public float MergeHp { get; private set; }
    public float MergeHpMax { get; private set; } = 1;
    public bool MergeGuarded => _mGuardT > 0;
    public bool Merged => Form?.Pet != null;
    float _mGuardT, _mRallyT, _mRallyMul = 1, _mHurtT;

    /// <summary>The merge key and the Pets menu button: merge with the active pet, or part from it.</summary>
    public void PetMergeToggle()
    {
        if (Merged) { FormRevert(); return; }
        string? why = SoulMerge.Why(this);
        if (why != null) { Ui.Note(why, new Color(1f, .7f, .55f)); return; }
        var a = PetWorld.Active!; var o = PetWorld.Out;
        if (Form != null) FormRevert(true);   // out of an animal or spirit form first
        var f = SoulMerge.FormOf(a);
        if (f.Abilities.Count == 0) { Ui.Note($"{a.Name()} knows nothing to fight with", new Color(1f, .7f, .55f)); return; }
        // the pet's soul streams into the hero
        if (o != null && IsInstanceValid(o))
        {
            var from = o.GlobalPosition + Vector3.Up * .8f; var to = GlobalPosition + Vector3.Up * 1.1f;
            Vfx.Lightning(from, to, f.Col, .35f); Fx.Burst(from, f.Col, 18, 3f, .6f, .12f, 1.2f, "twirl");
        }
        MergeHpMax = SoulMerge.PoolMax(a); MergeHp = MergeHpMax * Mathf.Clamp(a.HpFrac, .05f, 1f);
        _mGuardT = 0; _mRallyT = 0; _mRallyMul = 1; _mHurtT = 99;
        FormEnter(f, f.Dur);
        PetWorld.Despawn();   // the companion is inside us now (PetWorld.Tick keeps it away while merged)
        Ui.Banner("Soul Merge", $"you and {a.Name()} are one");
        Game.Notify();
    }

    /// <summary>Every merged frame (FormTick): the pet left the party, guard and rally timers, the pool's slow regeneration, bond. false = the merge ended.</summary>
    bool MergeTick(FormDef f, float dt)
    {
        var p = f.Pet!;
        if (PetWorld.Active != p || !Game.D.Pets.Contains(p)) { FormRevert(); return false; }   // set aside or released in the menu
        if (Arenas.Active) { FormRevert(true); return false; }
        _mGuardT -= dt; _mRallyT -= dt; if (_mRallyT <= 0) _mRallyMul = 1; _mHurtT += dt;
        if (_mHurtT > PetDb.World("regenDelay", 5)) MergeHp = Mathf.Min(MergeHpMax, MergeHp + MergeHpMax * PetDb.World("regen", .03f) * .5f * (1 + PetTree.Mod(p, "regenP") / 100f) * dt);
        p.HpFrac = Mathf.Clamp(MergeHp / Mathf.Max(1f, MergeHpMax), 0, 1);
        p.Bond = Mathf.Min(100, p.Bond + dt / 60f * PetDb.R("bondPerMinute", .5f));
        return true;
    }

    /// <summary>The merge ends (FormRevert): the pet keeps the health it has, or goes to its cube if the pool ran dry; the cooldown starts.</summary>
    void MergeEnd(FormDef f, bool silent)
    {
        var p = f.Pet!; bool spent = MergeHp <= 0;
        if (spent) { p.HpFrac = 0; p.KoT = PetDb.R("reviveTime", 60); }
        else p.HpFrac = Mathf.Clamp(MergeHp / Mathf.Max(1f, MergeHpMax), .05f, 1f);
        SoulMerge.CdMax = SoulMerge.CdLeft = SoulMerge.Cooldown(p);
        _mGuardT = 0; _mRallyT = 0; _mRallyMul = 1;
        if (!silent)
        {
            FormFx(f, false);
            Vfx.Flash(GlobalPosition + Vector3.Up * 1.2f, f.Col, 3f, 5f, .5f); Fx.Burst(GlobalPosition + Vector3.Up, f.Col, 24, 4f, .8f, .12f, 1.4f, "twirl");
            Ui.Note(spent ? $"The merge breaks: {p.Name()} is spent and returns to its cube ({p.KoT:0} s)" : $"You and {p.Name()} part. Soul Merge ready in {SoulMerge.CdLeft:0} s.", spent ? new Color(1f, .6f, .5f) : f.Col.Lightened(.25f));
        }
        Game.Notify();
    }

    /// <summary>Player.TakeHit while merged: the blow lands on the pool (the pet's defence, Guard and tree), not on the hero. true = handled.</summary>
    bool MergeTakeHit(HitInfo h)
    {
        var f = Form; if (f?.Pet == null) return false;
        var p = f.Pet;
        if (h.Attacker is Enemy ae && IsInstanceValid(ae) && !ae.Dead) Targeting.NoteHostile(ae);
        float def = h.Type == "true" ? 0 : p.Stats().Def * PetDb.World("defK", 1.5f);
        float dmg = h.Damage * 100f / (100f + def) * (_mGuardT > 0 ? .5f : 1f) * Mathf.Max(.3f, 1 + PetTree.Mod(p, "guardP") / 100f);
        if (h.Attacker is Enemy src && IsInstanceValid(src)) dmg *= src.Status.DealtMul;
        int n = Mathf.Max(1, Mathf.RoundToInt(dmg)); MergeHp -= n; _mHurtT = 0; _inv = .2f; Fought();
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.1f, 0), "-" + n, h.Type is "physical" or "" ? new Color(1f, .55f, .45f) : Dmg.TypeColor(h.Type).Lerp(new Color(1, .4f, .35f), .3f), .8f);
        if (_formBody != null && IsInstanceValid(_formBody)) _formBody.PetFlinch(h.From);
        bool hard = h.Stagger || h.Stun > 0; Rig?.Shake(hard ? .14f : .05f);
        var away = GlobalPosition - h.From; away.Y = 0; if (hard && away.LengthSquared() > .001f) _hitKb += away.Normalized() * Mathf.Max(2f, h.Knock * .6f);
        Flag.Event($"merge pool took {n} {h.Type}, {Mathf.Max(0, MergeHp):0}/{MergeHpMax:0} left");
        if (MergeHp <= 0) { MergeHp = 0; FormRevert(); _stagger = Mathf.Max(_stagger, .5f); _inv = Mathf.Max(_inv, 1f); }   // the pet is spent: the hero stumbles out, briefly untouchable
        return true;
    }

    /// <summary>A merge ability's blow: the pet's world damage (its attack or magic against a share of the hero's weapon), skill power and tree.</summary>
    HitInfo MergeHit(PetState p, FormAbility a, float mul)
    {
        var st = p.Stats(); float stat = a.Type == "physical" ? st.Atk : Mathf.Max(st.Mag, st.Atk * .8f);
        float b = Mathf.Max(stat * PetDb.World("dmgMul", .9f) * PetDb.R("mergeDmgMul", 1.4f), Game.D.WpnDmg() * PetDb.R("mergeDmgFloor", .75f));
        float dmg = b * a.Power / 45f * PetTree.SkillPower(p, a.PetSkill) * _mRallyMul * mul * (float)GD.RandRange(.9, 1.1);
        bool crit = GD.Randf() < .06f + PetTree.Mod(p, "critP") / 100f; if (crit) dmg *= 1.6f;
        float leech = PetTree.Mod(p, "leechP"); if (leech > 0) MergeHp = Mathf.Min(MergeHpMax, MergeHp + dmg * leech / 100f);
        var h = new HitInfo { Damage = dmg, From = GlobalPosition, Knock = a.Knock, Stun = a.Stun, Crit = crit, Attacker = this, IsPlayer = true, Type = a.Type, Fire = a.Type == "fire", Stagger = a.Stun > 0 || a.Knock >= 6f, Kind = a.Kind == "melee" ? "light" : "" };
        foreach (var kv in a.Status) h.With(kv.Key, kv.Value);
        return h;
    }

    /// <summary>The merge-only abilities (heal, guard, rally, roar). false = an ordinary attack kind, done by FormDo.</summary>
    bool MergeDo(FormDef f, int idx, FormAbility a)
    {
        switch (a.Kind)
        {
            case "petheal":
            {
                float amt = MergeHpMax * a.Power / 100f; MergeHp = Mathf.Min(MergeHpMax, MergeHp + amt);
                FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.2f, 0), "+" + Mathf.RoundToInt(amt), new Color(.5f, 1f, .6f), .8f);
                Fx.Burst(GlobalPosition + Vector3.Up, new Color(.5f, 1f, .6f), 16, 3f, .6f, .1f, 2f, "magic"); Sfx.Play("heal", .7f);
                return true;
            }
            case "petguard":
                _mGuardT = Mathf.Max(1f, a.Dur); Fx.Ring(GlobalPosition + Vector3.Up * .1f, 1.8f, new Color(.7f, .85f, 1f), .5f); Sfx.Play("block", .7f);
                FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.3f, 0), a.Name, new Color(.7f, .85f, 1f), .8f);
                return true;
            case "petrally":
                _mRallyT = Mathf.Max(1f, a.Dur); _mRallyMul = Mathf.Max(1f, a.BuffMul); Fx.Ring(GlobalPosition + Vector3.Up * .1f, 2.6f, new Color(1f, .7f, .35f), .5f); Sfx.Play("roar", .6f, 1.3f);
                FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.3f, 0), a.Name, new Color(1f, .75f, .4f), .8f);
                return true;
            case "petdebuff":
            {
                var col = a.Type == "physical" ? new Color(1f, .75f, .45f) : Dmg.TypeColor(a.Type);
                foreach (var n in GetTree().GetNodesInGroup("enemies"))
                {
                    if (n is not Enemy e || e.Dead || !e.Active || e.PetBody || e.CatchBusy) continue;
                    var d = e.GlobalPosition - GlobalPosition; d.Y = 0; if (d.Length() > a.Radius + e.Def.R) continue;
                    foreach (var kv in a.Status) if (GD.Randf() < kv.Value) { e.Status.Add(kv.Key, Math.Max(1, (int)a.Dur), 0, 0); FloatText.Spawn(e, e.GlobalPosition + Vector3.Up * (e.HeightM() + .3f), Dmg.Status(kv.Key)?.Name ?? kv.Key, col, .6f); }
                }
                Fx.Ring(GlobalPosition + Vector3.Up * .1f, a.Radius, col, .45f); Sfx.Play("roar", .65f, 1.1f); Rig?.Shake(.08f);
                return true;
            }
        }
        return false;
    }
}
