using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// AutoPlay's fighting: closes in (or keeps a ranged weapon's distance), faces the foe with the camera, and mixes what a player does:
/// light chains (taps timed into the combo window), held chains, heavy attacks, a raised guard and parry taps when the foe is close and
/// hunting, side-steps and rolls, skills off cooldown, a health potion when low. Counts hits, damage dealt and taken for the report.
/// </summary>
public partial class AutoPlay
{
    public int Swings, Heavies, Guards, Parries, Rolls, SkillCasts, Kills, PotionsDrunk;

    public bool RangedHero => Weapons.Get(Game.D.WType()).Ranged;

    /// <summary>A monster whose body is within 'len' metres straight ahead (knee or chest ray along the view's heading), or null.</summary>
    Enemy? BodyAhead(float len)
    {
        var space = P.GetWorld3D().DirectSpaceState; float yaw = Yaw; var fwd = new Vector3(-Mathf.Sin(yaw), 0, -Mathf.Cos(yaw));
        var ex = new Godot.Collections.Array<Rid> { P.GetRid() };
        foreach (float h in new[] { .5f, 1.1f })
        {
            var q = PhysicsRayQueryParameters3D.Create(P.GlobalPosition + Vector3.Up * h, P.GlobalPosition + Vector3.Up * h + fwd * len, uint.MaxValue, ex);
            var hit = space.IntersectRay(q); if (hit.Count == 0) continue;
            for (Node? n = hit["collider"].AsGodotObject() as Node; n != null; n = n.GetParent()) if (n is Enemy en) return en;
        }
        return null;
    }

    /// <summary>Fights one foe until it dies, the hero dies, or the time is up. style: "mix" (everything), "melee" (no skills), "skills".</summary>
    /// <summary>A fight is on (Fight running): the hero_stuck detector holds off (bodies, swings and staggers hold the hero by design).</summary>
    public bool FightOn;

    /// <summary>The radius of a monster's own collider (Enemy.Ready: the capsule's radius is Def.R, not scaled; its hit body is R x scale).</summary>
    static float ColliderR(Enemy e)
    {
        foreach (var c in e.GetChildren()) if (c is CollisionShape3D { Shape: CapsuleShape3D cap }) return cap.Radius;
        return e.Def.R;
    }

    /// <summary>Build mode off (the build key, as a player does; set directly if the key did not take): with it on, Attack digs with the
    /// hotbar's block or tool instead of swinging the weapon.</summary>
    async Task LeaveBuildMode(string why)
    {
        if (!Player.BuildMode || !HasHero) return;
        await TapA(Inputs.BuildMode); await Frame();
        if (Player.BuildMode) Player.BuildMode = false;
        Timeline($"{why}: build mode was on (Attack would dig); turned off, the weapon in hand");
    }
    /// <summary>How far under the land the hero is (null: not under it): outside dungeons, more than 3 m below both the ground and the
    /// water there. Fights and pets are not judged down there.</summary>
    public static float? HeroUnderLand()
    {
        if (!HasHero || Dungeon.Active) return null; var p = P.GlobalPosition; float g = World.GroundAt(p.X, p.Z);
        return p.Y < g - 3f && p.Y < Lands.WaterAt(p.X, p.Z) - 3f ? g - p.Y : null;
    }

    public async Task<bool> Fight(Enemy e, float timeout = 40f, string style = "mix")
    {
        if (!IsInstanceValid(e) || e.IsQueuedForDeletion()) return true;
        string name = e.Def.N; float t = 0, hp0 = e.Hp, lastHp = e.DamageTaken, lastHit = 0, dmg0 = e.DamageTaken; int kills0 = Game.D.Kills; float myHp0 = P.Hp;
        float reach = RangedHero ? 9f : 2.3f; bool locked = false;
        float approachBest = float.MaxValue, approachStuck = 0; int stuckStage = 0; var approachFrom = P.GlobalPosition;
        // round 19: what the 'no headway' window saw (the hero's own travel and the foe's), and a spell of swinging when pressed against it
        float winTravel = 0, pressedUntil = -1f; var lastHeroPos = P.GlobalPosition; var winFoeFrom = e.GlobalPosition;
        // never fight with the build hotbar in hand: there Attack digs (round 19: a slime 'fought' with Stone in hand, no damage)
        await LeaveBuildMode($"fight {name}");
        // freed during that wait (round 21: the death phase's dev Ogre Brute, cleaned up as the dungeon phase began)
        if (!IsInstanceValid(e) || e.IsQueuedForDeletion()) { Timeline($"fight {name}: it was gone before the fight began"); return true; }
        // a foe at 0 hp or below that is not dead: its kill was already paid (Enemy.Die ran) but its state was set back to alive afterwards
        // (seen 2026-12-06: a Slime at -6/200 hp; thorns killed it during its own strike and the strike's end set it to Recover). Not a fight.
        if (e.Hp <= 0 && !e.Dead)
        {
            Issue("medium", "foe_alive_at_zero_hp", $"{name} stands at {e.Hp:0}/{e.MaxHp:0} hp but is not dead (killed while striking, then set back to alive; its kill already counted)", shotOk: true);
            return true;
        }
        Timeline($"fight {name} (level {e.Level}, {e.Hp:0}/{e.MaxHp:0} hp) style {style}");
        FightOn = true; Enemy? main = null;   // the main target while an add close by is fought first
        try
        {
            while (t < timeout)
            {
                if (!IsInstanceValid(e) || e.IsQueuedForDeletion() || e.Dead || e.Hp <= 0)
                {
                    // an add fought first is down: back to the main target (round 23: Warchief Grukk's goblins)
                    if (main != null && IsInstanceValid(main) && !main.IsQueuedForDeletion() && !main.Dead && main.Hp > 0)
                    {
                        e = main; main = null; name = e.Def.N; lastHp = e.DamageTaken; lastHit = t; approachStuck = 0; stuckStage = 0; approachBest = float.MaxValue;
                        Timeline($"fight: the add is down; back to {name} ({e.Hp:0}/{e.MaxHp:0} hp)"); continue;
                    }
                    break;
                }
                if (!HasHero || P.Dead) { Timeline($"died fighting {name}"); return false; }
                if (Ui.AnyOpen && Ui.InGame) Ui.I!.Close();
                // the game refuses melee from the saddle ('Dismount to fight (T)', round 23: six wolf swings from horseback): get off first
                if (P.Mounted)
                {
                    await TapA(Inputs.Mount); bool off = await Until(() => !HasHero || !P.Mounted, 2f, .05f);
                    if (HasHero && P.Mounted) { P.ToggleMount(true); off = !P.Mounted; }
                    Timeline($"fight {name}: the hero was riding; dismounted {(off ? "" : "(failed) ")}before fighting"); t += .3f; continue;
                }
                // a summoned add or a monster hunting the hero within 2.5 m: that one first, then the main target (round 23: the bot was
                // 'pressed against' the goblins ringing Warchief Grukk, 3.8 m from his centre)
                if (main == null && NearestFoe(2.5f, x => x != e && !x.IsQueuedForDeletion() && (x.Summoned || x.Hunting)) is { } add)
                {
                    Timeline($"fight {name}: {(add.Summoned ? "a summoned" : "a hunting")} {add.Def.N} is {(add.GlobalPosition - P.GlobalPosition).Length():0.0} m away; fighting it first");
                    main = e; e = add; name = e.Def.N; lastHp = e.DamageTaken; lastHit = t; approachStuck = 0; stuckStage = 0; approachBest = float.MaxValue; pressedUntil = -1f;
                    continue;
                }
                // full 3D distance (round 17: hero and pet under the world, the wolf 70 m above, read as '0.5 m' flat)
                // distance to the foe's body, not its middle: a big boss (Barrow King, r 1.8 m) is touched at 2.2-2.7 m from its centre,
                // beyond the 2.3 m reach (round 18: pushed into it 'past what stands between')
                var to = e.GlobalPosition - P.GlobalPosition; float d = Mathf.Max(0f, to.Length() - Mathf.Max(0f, e.Def.R * e.ScaleF() - .5f));
                if (HeroUnderLand() is { } under)
                {
                    Timeline($"fight {name}: the hero is {under:0} m under the land at {Fmt(P.GlobalPosition)} (foe {to.Y:+0;-0} m above): back to the surface, the fight not judged meanwhile");
                    await Hop(World.OnGround(P.GlobalPosition.X, P.GlobalPosition.Z, .5f), "the hero was under the land in a fight"); lastHit = t; continue;
                }
                if (d > 40f) { if (!await MoveTo(() => IsInstanceValid(e) ? e.GlobalPosition : P.GlobalPosition, 12f, 20f, label: name)) break; continue; }
                // lock on now and then (Tab), as players do in a duel
                if (!locked && d < 15f && Rng.NextDouble() < .5) { await TapA(Inputs.Lock); locked = true; }
                TurnToward(e.GlobalPosition, .6f);
                if (P.Hp < Game.D.MaxHp() * .35f && Game.D.HpPot > 0) { await TapA(Inputs.PotHp); PotionsDrunk++; }
                // a monster's body right in front (the foe itself, wider than its middle suggests, or another one in a doorway): that is
                // within reach, so strike it instead of pushing into it (round 10: pressed into a Wraith in a dungeon doorway for 30 s)
                var bodyAhead = d > reach ? BodyAhead(2.4f) : null;
                if (bodyAhead != null && bodyAhead != e && bodyAhead.Hp > 0 && !bodyAhead.Dead && (bodyAhead.Type == e.Type || bodyAhead.Hunting))
                {
                    // another one of the same kind (the lair's shades all bear the hero's name) or one hunting the hero: fight that one
                    // instead of three swings at it and back to pushing (round 19: 'Shade of Briimir stands in the way' while fighting a Shade of Briimir)
                    Timeline($"fight {name}: another {bodyAhead.Def.N} ({(bodyAhead.Hunting ? "hunting the hero" : "same kind")}, {(bodyAhead.GlobalPosition - P.GlobalPosition).Length():0.0} m) stands in the way; fighting that one");
                    e = bodyAhead; name = e.Def.N; lastHp = e.DamageTaken; lastHit = t; approachStuck = 0; stuckStage = 0; approachBest = float.MaxValue;
                    continue;
                }
                if (bodyAhead != null && bodyAhead != e && bodyAhead.Hp > 0 && !bodyAhead.Dead)
                {
                    Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false);
                    Timeline($"fight {name}: {bodyAhead.Def.N} stands in the way; striking it");
                    TurnToward(bodyAhead.GlobalPosition, 1f); t += await LightChain(3); approachStuck = 0; stuckStage = 0;
                    lastHit = t;   // swings at a blocker are not 'attacks on the target without damage' (round 14: a slime in the way)
                    continue;
                }
                if (d > reach && bodyAhead == null && t >= pressedUntil)
                {
                    Hold(Inputs.Forward, true); Hold(Inputs.Sprint, d > 8f && P.St > 25f);
                    if (P.IsOnFloor() && BlockedAhead()) await TapA(Inputs.Jump);
                    // a tree trunk, a pillar or a wall between the hero and the foe: round it on the open side (round 8: held against a trunk 3 s)
                    if (P.IsOnFloor() && d > 3f && TallAhead() && SideOpen() is { } so)
                    {
                        string sk = so > 0 ? Inputs.Right : Inputs.Left; Hold(sk, true); await Wait(.5f); Hold(sk, false); t += .5f;
                    }
                    await Wait(.1f); t += .1f;
                    lastHit = t;   // walking up is not 'attacking without damage' (round 12: a 46 m walk counted toward the 14 s)
                    // no headway toward the foe: escalate, never the same push for more than ~1.5 s (round 10: 30 s against a thin trunk)
                    float nd = IsInstanceValid(e) ? (e.GlobalPosition - P.GlobalPosition).Length() : 0f;
                    // headway is the hero's own: a foe walking up to a held hero shrank the distance and reset the escalation before
                    // its jump stage (round 12: hero_stuck at an arena tier wall after the side-steps, no jump)
                    var hp2 = P.GlobalPosition; bool heroMoved = Flat(hp2 - approachFrom) > .3f;
                    winTravel += Flat(hp2 - lastHeroPos); lastHeroPos = hp2;
                    if (heroMoved) approachFrom = hp2;
                    if (!IsInstanceValid(e)) continue;
                    // pressed against the target, whatever its size: the hero held still while walking at it, and the target's body is
                    // straight ahead or its collider/body edge within 2.5 m flat: that is reach, so swing (round 19: Scarletta, r 1.5 x 3.2)
                    var tf = e.GlobalPosition - hp2; float bodyR = Mathf.Max(ColliderR(e), e.Def.R * e.ScaleF());
                    if (!heroMoved && approachStuck >= .4f && Mathf.Abs(tf.Y) < Mathf.Max(3f, e.HeightM()) && (BodyAhead(3.5f) == e || Flat(tf) <= bodyR + 2.5f))
                    {
                        Timeline($"fight {name}: pressed against it (centre {tf.Length():0.0} m, {Flat(tf):0.0} flat, body r {bodyR:0.0}): swinging");
                        Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false); pressedUntil = t + 2.5f; approachStuck = 0; stuckStage = 0; continue;
                    }
                    if (nd < approachBest - .4f && heroMoved) { approachBest = nd; approachStuck = 0; stuckStage = 0; winTravel = 0; winFoeFrom = e.GlobalPosition; }
                    else if ((approachStuck += .1f) >= 1.5f)
                    {
                        float foeMoved = Flat(e.GlobalPosition - winFoeFrom), heroWent = winTravel;
                        var ah = BodyAhead(3.5f); string ahead = ah == null ? "nothing" : ah == e ? "the target" : ah.Def.N;
                        string diag = $"[d {d:0.0}, centre {tf.Length():0.0} ({Flat(tf):0.0} flat, {tf.Y:+0.0;-0.0} up), R*scale {e.Def.R * e.ScaleF():0.0}, collider r {ColliderR(e):0.0}, " +
                                      $"body ahead: {ahead}, hero went {heroWent:0.0} m, foe went {foeMoved:0.0} m in {approachStuck:0.0} s]";
                        approachStuck = 0; approachBest = nd; winTravel = 0; winFoeFrom = e.GlobalPosition;
                        // the hero walked but the foe kept its distance (a boss that dashes past and blinks): no wall to get round, keep chasing
                        if (heroWent > 1.5f) { Timeline($"fight {name}: no headway, the foe keeps its distance {diag}: chasing on"); Hold(Inputs.Sprint, P.St > 25f); continue; }
                        stuckStage++;
                        Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false);
                        int sd = SideOpen() ?? (Rng.Next(2) == 0 ? 1 : -1);
                        switch (stuckStage)
                        {
                            case 1: Timeline($"fight {name}: no headway {diag}, side-step {(sd > 0 ? "right" : "left")}"); await TapA(sd > 0 ? Inputs.Right : Inputs.Left, .8f); t += .8f; break;
                            case 2: Timeline($"fight {name}: no headway {diag}, back 2 m and side-step {(sd > 0 ? "left" : "right")}"); await TapA(Inputs.Back, .7f); await TapA(sd > 0 ? Inputs.Left : Inputs.Right, 1f); t += 1.7f; break;
                            case 3: Timeline($"fight {name}: no headway {diag}, jump forward"); Hold(Inputs.Forward, true); await TapA(Inputs.Jump); await Wait(.6f); Hold(Inputs.Forward, false); t += .6f; break;
                            default:
                                if (IsInstanceValid(e) && nd < 60f)
                                {
                                    Issue("low", "fight_path_blocked", $"could not get to {name} ({nd:0.0} m) past what stands between at {Fmt(P.GlobalPosition)}", shotOk: true);
                                    await Hop(ClearSpot(e.GlobalPosition, 2f), $"toward {name}: no headway after side-steps, backing off and a jump");
                                }
                                stuckStage = 0; break;
                        }
                    }
                    continue;
                }
                Hold(Inputs.Forward, false); Hold(Inputs.Sprint, false);
                // in reach: face the foe fully before the swing (the .6 turn above left a goblin beside or below the hero swung past, round 14)
                // (a full turn, by the hero's own line, not the crosshair's: at 1-2 m the over-the-shoulder offset aims the camera past a foe at the hero's side)
                for (int f = 0; f < 2 && IsInstanceValid(e); f++) { var fl = e.GlobalPosition - P.GlobalPosition; TurnTo(Util.YawTo(fl.X, fl.Z), 10f); await Frame(); }
                if (!IsInstanceValid(e) || e.Dead) break;
                if (RangedHero && d < 4f) { Hold(Inputs.Back, true); await Wait(.35f); Hold(Inputs.Back, false); t += .35f; }
                double r = Rng.NextDouble(); float spent;
                // winded: a player backs off behind the guard until stamina comes back, rather than mashing refused swings
                // (round 26: 14 s of 'Out of stamina' at a slime was reported as a fight that did no damage)
                if (style != "skills" && P.St < Game.D.MaxSt() * .12f)
                {
                    float st0 = P.St, w0 = 0f; Timeline($"fight {name}: winded (stamina {P.St:0}/{Game.D.MaxSt():0}), backing off to recover");
                    // step away and circle out of reach (not behind the guard: blocked hits cost stamina, round 27 went 9 -> 0 guarding)
                    string side = Rng.Next(2) == 0 ? Inputs.Left : Inputs.Right;
                    Hold(Inputs.Back, true); await Wait(.8f); w0 += .8f;
                    while (HasHero && P.St < Game.D.MaxSt() * .5f && w0 < 6f && IsInstanceValid(e) && !e.Dead)
                    {
                        float gapE = e.GlobalPosition.DistanceTo(P.GlobalPosition);
                        Hold(Inputs.Back, gapE < 4f); Hold(side, gapE < 6f);
                        var fl = e.GlobalPosition - P.GlobalPosition; TurnTo(Util.YawTo(fl.X, fl.Z), 6f);
                        await Wait(.25f); w0 += .25f;
                    }
                    Hold(Inputs.Back, false); Hold(side, false);
                    Timeline($"fight {name}: stamina {st0:0} -> {(HasHero ? P.St : 0):0} in {w0:0.0} s");
                    t += w0; lastHit += w0; continue;
                }
                if (style == "skills" || (style == "mix" && r < .22)) spent = await UseSomeSkill(e);
                else if (r < .5 || style == "melee" && r < .6) spent = await LightChain(Rng.Next(2, 6))   /* chains are 4-5 hits now (data/attacks.json) */;
                else if (r < .62) { await TapA(Inputs.Heavy); Heavies++; await Wait(.7f); spent = .8f; }
                else if (r < .74 && e.Hunting) spent = await GuardUp();
                else if (r < .84) spent = await SideStep();
                else { await TapA(Inputs.Attack, .9f); Swings += 2; spent = .9f; }   // held: the chain on repeat
                t += spent;
                // damage dealt, not net health: a boss healing itself (Scarletta's rot wave) hides real hits from a health check
                if (IsInstanceValid(e)) { if (e.DamageTaken > lastHp + .01f) { lastHp = e.DamageTaken; lastHit = t; } }
                if (t - lastHit > 14f && IsInstanceValid(e) && !e.Dead)
                {
                    var gap = e.GlobalPosition - P.GlobalPosition;
                    if (Mathf.Abs(gap.Y) > 2.5f) Timeline($"fight {name}: no damage in 14 s, but the foe is {gap.Y:+0.0;-0.0} m above/below ({Flat(gap):0.0} m flat): not judged");
                    else Issue("medium", "fight_no_damage", $"{name}: 14 s of attacks at {d:0.0} m ({Flat(gap):0.0} m flat, {gap.Y:+0.0;-0.0} m up) without a point of damage (hp {e.Hp:0}/{e.MaxHp:0}, weapon {Game.D.WType()}{(Game.D.Weapon is { } wpn && Durability.Broken(wpn) ? ", worn out" : "")})", shotOk: true);
                    lastHit = t;   // once per 14 s
                    if (style != "skills") { Hold(Inputs.Forward, true); await Wait(.4f); Hold(Inputs.Forward, false); }
                }
            }
        }
        finally { FightOn = false; ReleaseAll(); if (locked && Targeting.Current != null) Targeting.Clear(); }
        // time ran out while on an add: the result is about the main target
        if (main != null && IsInstanceValid(main)) { e = main; name = e.Def.N; lastHp = e.DamageTaken; }
        // a freed foe only counts as killed if the hero had hurt it (round 20: the death phase's dev brute, cleaned up between phases,
        // was 'killed in 0 s at full hp' and raised kill_not_counted); never touch a freed foe's fields below
        bool freed = !IsInstanceValid(e);
        bool dead = freed ? lastHp > dmg0 + .01f : e.Dead || e.Hp <= 0;   // lastHp holds the last DamageTaken seen
        if (dead) Kills++;
        Timeline($"fight {name}: {(dead ? "killed" : "not killed")} in {t:0} s, hero hp {myHp0:0} -> {(HasHero ? P.Hp : 0):0}, kills {kills0} -> {Game.D.Kills}");
        if (dead && Game.D.Kills <= kills0 && (freed || !e.Summoned)) Issue("medium", "kill_not_counted", $"{name} died but the kill count did not go up");
        return dead;
    }

    /// <summary>A light chain: taps in rhythm (the next press inside the chain window).</summary>
    async Task<float> LightChain(int n)
    {
        float t = 0;
        for (int i = 0; i < n; i++) { await TapA(Inputs.Attack); Swings++; float gap = .22f + (float)Rng.NextDouble() * .2f; await Wait(gap); t += gap + .07f; }
        return t;
    }
    /// <summary>Guard: held a while (blocking), or a quick tap (a parry try).</summary>
    async Task<float> GuardUp()
    {
        Guards++;
        if (Rng.NextDouble() < .5) { await TapA(Inputs.Guard, .12f); Parries++; await Wait(.4f); return .55f; }
        float h = .4f + (float)Rng.NextDouble() * .6f; await TapA(Inputs.Guard, h); return h;
    }
    /// <summary>A side-step (strafe) or a roll to a side or back.</summary>
    async Task<float> SideStep()
    {
        string dir = Rng.Next(3) switch { 0 => Inputs.Left, 1 => Inputs.Right, _ => Inputs.Back };
        Hold(dir, true);
        if (Rng.NextDouble() < .6) { await Wait(.05f); await TapA(Inputs.Roll); Rolls++; await Wait(.45f); }
        else await Wait(.45f);
        Hold(dir, false); return .6f;
    }
    /// <summary>One skill from the bar that is off cooldown and paid for; held past the tap time now and then (a channel).</summary>
    async Task<float> UseSomeSkill(Enemy? e)
    {
        var bar = Game.D.Bar; var ready = new List<int>();
        for (int i = 0; i < bar.Length; i++) if (!string.IsNullOrEmpty(bar[i]) && P.CdOf(bar[i]) <= 0 && Skills.Get(bar[i]) != null) ready.Add(i);
        if (ready.Count == 0) return await LightChain(2);
        int s = ready[Rng.Next(ready.Count)]; string id = bar[s]; var def = Skills.Get(id);
        if (e != null && IsInstanceValid(e)) Targeting.Set(e);
        bool chan = SpellChannel.Can(def) && Rng.NextDouble() < .35;
        float hold = chan ? .6f + (float)Rng.NextDouble() * 2.2f : .07f;
        await TapA("spell" + (s + 1), hold); SkillCasts++;
        NoteCast(id);
        float w = Mathf.Clamp(Skills.Compute(id).Cast + .3f, .3f, 2f); await Wait(w);
        return hold + w;
    }

    // ---------------------------------------------------------------- backstab: sneak behind an unaware foe and hold attack
    public async Task<bool> TryBackstab(Enemy e)
    {
        if (!IsInstanceValid(e) || e.Dead) return false;
        Timeline($"backstab try on {e.Def.N}");
        await MoveTo(() => IsInstanceValid(e) ? e.GlobalPosition : P.GlobalPosition, 7f, 25f, sprint: false, label: e.Def.N);
        if (!P.Sneaking) await TapA(Inputs.Sneak);
        try
        {
            // circle round it at arm's length, eight points, until the prompt shows
            // the points follow the foe as it wanders (a fixed point was left behind by a grazing boar: goal_timeout x7 in round 2), the
            // walk stops as soon as the prompt shows, and a point not reached in 4 s is just the next try (no issue: the foe moved)
            for (int k = 0; k < 10 && IsInstanceValid(e) && !e.Dead; k++)
            {
                if (!e.Unaware) { Timeline($"backstab on {e.Def.N}: it noticed the hero"); break; }
                float off = (float)(k * Mathf.Tau / 8f);
                Vector3 Spot() { if (!IsInstanceValid(e)) return P.GlobalPosition; float a = off + e.Rotation.Y; return e.GlobalPosition + new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)) * 1.6f; }
                double until = Now + 4;
                while (Now < until && IsInstanceValid(e) && P.BackstabPrompt == "" && Flat(Spot() - P.GlobalPosition) > .6f)
                    await MoveTo(Spot, .6f, .5f, sprint: false, shortcut: false, label: "behind " + e.Def.N, report: false);
                if (!IsInstanceValid(e)) break;
                TurnToward(e.GlobalPosition, 3f); await Wait(.2f);
                if (P.BackstabPrompt != "")
                {
                    await TapA(Inputs.Attack, .7f);
                    bool cine = await Until(() => P.BackstabCine, 1.2f);
                    Timeline($"backstab on {e.Def.N}: prompt seen, cinematic {(cine ? "played" : "did not play")}");
                    if (!cine) Issue("medium", "backstab_failed", $"the backstab prompt showed behind {e.Def.N} but holding attack did not start the backstab", shotOk: true);
                    await Wait(2.5f); return cine;
                }
            }
            Timeline($"backstab on {e.Def.N}: no prompt from any side (it may have noticed the hero)");
            return false;
        }
        finally { if (HasHero && P.Sneaking) await TapA(Inputs.Sneak); }
    }
}
