using Godot;

namespace TwinRealms;

/// <summary>
/// The wandering fliers' brain (2026-12-06; SkyLife.cs spawns them, data/flyers.json). Set <see cref="SkyMode"/> before the monster enters
/// the tree and Enemy._PhysicsProcess hands it here instead of the ground AI (and skips the ground rescue):
///   "sky"  - wide loops at SkyAlt over the ground round SkyCentre (sky drakes, harpies, wisps); now and then (SkySwoopEvery, and whenever
///            struck) it dives at the hero, strikes in passing and climbs back out to its loop. Neutral kinds only dive once struck.
///   "cave" - flits between free air cells round its home underground (cave bats), never into a solid block; swoops at a hero in reach.
/// No allocations per tick: block reads (BlockWorld.At) and a few vectors.
/// </summary>
public partial class Enemy
{
    /// <summary>"" = not a wandering flier; "sky" or "cave".</summary>
    public string SkyMode = "";
    public float SkyAlt = 40f, SkyRadius = 60f, SkySwoopEvery = 25f;
    public Vector3 SkyCentre;
    /// <summary>The hero is under the land here (SkyLife: sky fliers do not dive into caves).</summary>
    public static bool HeroUnder;
    float _skyAng = -1, _skySwoop = 8f, _skyRepick; Vector3 _skyTo; bool _skyInit;

    static bool SkySolid(Vector3 p)
    {
        byte id = BlockWorld.At(p); if (id == 0) return false; if (id == 255) return true;   // (not made yet: keep out)
        var d = Blocks.Def(id); return d.Solid && !d.IsFluid;
    }

    void SkyTick(float dt)
    {
        if (!_skyInit) { _skyInit = true; _state = State.Idle; _skySwoop = SkySwoopEvery * (.4f + GD.Randf() * .6f); if (SkyCentre == Vector3.Zero) SkyCentre = GlobalPosition; }
        var pl = _hero; bool plOk = pl is IDamageable pd && !pd.Dead && pl is not Player { Veiled: true };
        var pos = GlobalPosition; var toP = plOk ? pl!.GlobalPosition - pos : Vector3.Zero; float dist = plOk ? toP.Length() : 999f;
        bool cave = SkyMode == "cave"; _flying = true;
        _flyCd -= dt; if (_flyAtk > 0) _flyAtk -= dt; _skySwoop -= dt;
        if (_state == State.Stagger) { _stun -= dt; if (_stun <= 0) _state = State.Chase; }
        else if (_state is State.Sleep or State.Return or State.Flee) _state = State.Idle;
        else if (_state is State.Wind or State.Strike or State.Recover or State.Breath) _state = State.Chase;
        Vector3 want; float speed = Def.Spd * (cave ? .6f : .55f);
        switch (_state)
        {
            case State.Stagger: want = pos; break;   // stunned: hangs in the air
            case State.Chase:
            {
                if (!plOk || dist > (cave ? 30f : Mathf.Max(SkyRadius * 2.2f, 90f)) || (!cave && HeroUnder)) { _state = State.Idle; DropAggro(); _flyClimb = 0; goto default; }
                if (_flyClimb > 0)
                {   // pulling out after a pass
                    _flyClimb -= dt; speed = Def.Spd;
                    if (cave) { if (_skyTo == Vector3.Zero || pos.DistanceSquaredTo(_skyTo) < 1f) PickCaveSpot(pos); want = _skyTo; }
                    else { var away = new Vector3(-toP.X, 0, -toP.Z); away = away.LengthSquared() < .01f ? Vector3.Forward : away.Normalized(); want = pos + away * 10f; want.Y = World.GroundAt(pos.X, pos.Z) + SkyAlt * .8f; }
                    if (_flyClimb <= 0 && !cave) { _state = State.Idle; _skySwoop = SkySwoopEvery * (.6f + GD.Randf() * .8f); }
                }
                else
                {   // the dive
                    want = pl!.GlobalPosition + Vector3.Up * 1.2f; speed = Def.Spd * (cave ? 1.3f : 1.6f);
                    if (dist < Def.Reach * .6f + .8f && _flyCd <= 0)
                    {
                        _flyCd = Def.Cd; _flyClimb = cave ? 1.2f + GD.Randf() * .8f : 2.6f + GD.Randf() * 1.2f; _flyAtk = .35f; _swingSerial++; _skyTo = Vector3.Zero;
                        if (Def.Dmg > 0) ((IDamageable)pl!).TakeHit(OnHit(new HitInfo { Damage = Damage, From = pos, Knock = HeightM() > 2f ? 7f : 2f, Attacker = this }));
                        if (HeightM() > 2f) { Fx.Dust(pl!.GlobalPosition, 2.5f); Sfx.PlayAt(this, "roar", pos, .8f, .8f); }
                    }
                }
                break;
            }
            default:
            {
                if (cave)
                {
                    _skyRepick -= dt;
                    if (_skyTo == Vector3.Zero || _skyRepick <= 0 || pos.DistanceSquaredTo(_skyTo) < .8f) PickCaveSpot(_home);
                    want = _skyTo;
                    if (plOk && !Def.Neutral && Def.Dmg > 0 && dist < AggroR && _skySwoop <= 0) { _state = State.Chase; Alert(); }
                }
                else
                {
                    if (_skyAng < 0) _skyAng = (GetInstanceId() % 628) / 100f;
                    if (plOk)
                    {   // the loop drifts after a hero who walks off, so it stays overhead (and in the monsters' waking range)
                        var hc = new Vector3(pl!.GlobalPosition.X, SkyCentre.Y, pl.GlobalPosition.Z);
                        if (hc.DistanceSquaredTo(SkyCentre) > SkyRadius * SkyRadius * .36f) SkyCentre = SkyCentre.MoveToward(hc, Def.Spd * .35f * dt);
                    }
                    _skyAng += dt * Def.Spd * .5f / Mathf.Max(4f, SkyRadius);
                    want = SkyCentre + new Vector3(Mathf.Cos(_skyAng) * SkyRadius, 0, Mathf.Sin(_skyAng) * SkyRadius);
                    want.Y = Mathf.Max(World.GroundAt(want.X, want.Z), World.GroundAt(pos.X, pos.Z)) + SkyAlt + Mathf.Sin(_skyAng * 1.7f) * SkyAlt * .12f;
                    if (plOk && !Def.Neutral && Def.Dmg > 0 && !HeroUnder && _skySwoop <= 0 && new Vector2(toP.X, toP.Z).Length() < SkyRadius * 1.6f + 20f) { _state = State.Chase; Alert(); }
                }
                break;
            }
        }
        var d = want - pos; float len = d.Length();
        var vel = len > .15f ? d / len * Mathf.Min(speed * Status.SpeedMul, len / Mathf.Max(dt, .001f)) : Vector3.Zero;
        _kb = _kb.MoveToward(Vector3.Zero, 22f * dt);
        var np = pos + (vel + _kb) * dt;
        if (cave)
        {   // never into rock: try sliding along the axes, else stay and pick another spot
            if (SkySolid(np) || SkySolid(np + Vector3.Up * .3f))
            {
                var sx = new Vector3(np.X, pos.Y, pos.Z); var sy = new Vector3(pos.X, np.Y, pos.Z); var sz = new Vector3(pos.X, pos.Y, np.Z);
                np = !SkySolid(sy) ? sy : !SkySolid(sx) ? sx : !SkySolid(sz) ? sz : pos;
                _skyTo = Vector3.Zero;
            }
        }
        else np.Y = Mathf.Max(np.Y, World.GroundAt(np.X, np.Z) + 1.5f);
        GlobalPosition = np; Velocity = vel;
        if (vel.X * vel.X + vel.Z * vel.Z > .04f) _yaw = Mathf.LerpAngle(_yaw, Util.YawTo(vel.X, vel.Z), 1f - Mathf.Exp(-(cave ? 8f : 3f) * dt));
        Rotation = new Vector3(0, _yaw, 0);
        AnimateCreature();
    }

    /// <summary>A free air cell within a few metres of around (a handful of tries; stays put if none).</summary>
    void PickCaveSpot(Vector3 around)
    {
        _skyRepick = 2.5f + GD.Randf() * 2f;
        for (int i = 0; i < 6; i++)
        {
            var p = around + new Vector3((GD.Randf() - .5f) * 12f, (GD.Randf() - .3f) * 3f, (GD.Randf() - .5f) * 12f);
            if (!SkySolid(p) && !SkySolid(p + Vector3.Up * .6f) && !SkySolid(p + Vector3.Down * .6f)) { _skyTo = p; return; }
        }
        _skyTo = GlobalPosition;
    }
}
