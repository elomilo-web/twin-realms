using Godot;

namespace TwinRealms;

// Keeps the hero out of walls. Block walls are one-sided face meshes (BlockWorld), so a body placed directly inside one
// (blinks, shadow steps, rushes, being thrown) is not pushed back out and falls through the world. Every move that
// places the hero goes through SafeSpot, and Unstick frees a hero that still ends up inside solid ground.
public partial class Player
{
    static readonly CapsuleShape3D _safeCap = new() { Radius = .38f, Height = 1.7f };   // a hair smaller than the body (0.4 x 1.8)
    const float SafeLift = .95f;   // capsule centre above the feet: its bottom clears the floor by 0.1 m
    // the "wedged" test: the body's core, well clear of the floor and the sides. The full capsule above touches any slope steeper than
    // ~38 degrees (walkable up to 50) and a block edge under a perched hero, and lifting the hero out of those every 0.4 s (velocity zeroed)
    // stopped him dead on slopes and steps (autoplay hero_stuck_path, 2026-12-06). Only a body truly inside a wall overlaps the core.
    static readonly CapsuleShape3D _coreCap = new() { Radius = .26f, Height = 1.1f };
    const float CoreLift = 1.05f;   // core centre above the feet: bottom 0.5 m up, top 1.6 m
    float _unstickT, _stuckT, _jumpBuf, _perchT;
    Vector3 _perchAt;

    /// <summary>The jump may start: on the floor, just off it (coyote time: game.move.coyote), or perched on an edge.</summary>
    bool JumpGround()
    {
        if (IsOnFloor()) return true;
        if (Swimming || Flying || _onLadder || InBoat != null) return false;
        return (_airT < Tune.F("move.coyote", .12f) && Velocity.Y <= .5f) || _perchT >= .1f || Velocity.Y <= .5f && GroundNear();
    }
    bool _jumpWasDown;

    // ---------------------------------------------------------------- [JUMP] log (autoplay jump_failed "rose 0.00 m", rounds 3, 4 and 12):
    // a press that never made a jump says why ("[JUMP] refused: ..."), and a jump stopped in its first 0.3 s says by what ("[JUMP] blocked by")
    bool _jlWas, _jumpPend; float _jumpPendT, _jumpWatchT, _jumpY0; string _jumpWhy = "";
    void JumpPressSeen(bool captured)
    {
        bool down = Input.IsActionPressed(Inputs.Jump), edge = down && !_jlWas; _jlWas = down;
        if (!edge && !Input.IsActionJustPressed(Inputs.Jump) && !DevJump) return;
        if (_jumpPend) return;
        _jumpPend = true; _jumpPendT = .3f;
        if (!captured) { _jumpWhy = "not in play (the mouse is not captured)"; return; }
        var s = new System.Collections.Generic.List<string>();
        if (_rollT > 0) s.Add("rolling"); if (_bsT > 0) s.Add("back-stepping"); if (Flying) s.Add("flying"); if (_chOn) s.Add("channelling");
        if (Mounted) s.Add("mounted"); if (Swimming) s.Add("swimming"); if (_onLadder) s.Add("on a ladder");
        _jumpWhy = "the press never reached the jump code" + (s.Count > 0 ? " (" + string.Join(", ", s) + ")" : "");
    }
    void JumpHeld(string why) { if (_jumpPend) _jumpWhy = why; }
    string NoGroundWhy() => $"no ground to jump from (floor {IsOnFloor()}, air {_airT:0.00} s, vy {Velocity.Y:0.0}, perched {_perchT:0.00} s, ground near {GroundNear()}, swim {Swimming}, fly {Flying}, ladder {_onLadder}, boat {InBoat != null})";
    void JumpFired() { _jumpPend = false; _jumpWatchT = .3f; _jumpY0 = GlobalPosition.Y; }
    void JumpWatch(float dt, float movedY)
    {
        if (_jumpPend)
        {
            _jumpPendT -= dt;
            if (_jumpPendT <= 0 && _jumpBuf <= 0) { GD.Print($"[JUMP] refused: {_jumpWhy} at {GlobalPosition.X:0.0}, {GlobalPosition.Y:0.0}, {GlobalPosition.Z:0.0}"); _jumpPend = false; }
        }
        if (_jumpWatchT <= 0) return;
        _jumpWatchT -= dt;
        float rose = GlobalPosition.Y - _jumpY0;
        if (Mathf.Abs(GlobalPosition.Y - movedY) > .05f)
        { GD.Print($"[JUMP] moved by the safety code (perch / unstick / void) by {GlobalPosition.Y - movedY:0.00} m, {rose:0.00} m up so far"); _jumpWatchT = 0; return; }
        for (int i = 0; i < GetSlideCollisionCount(); i++)
        {
            var c = GetSlideCollision(i); if (c.GetNormal().Y > -.3f) continue;
            var who = c.GetCollider() as Node; string name = who == null ? "?" : who.GetParent() is Node par ? $"{par.Name}/{who.Name}" : who.Name.ToString();
            GD.Print($"[JUMP] blocked by {name} (shape {c.GetColliderShapeIndex()}) at {c.GetPosition().X:0.0}, {c.GetPosition().Y:0.0}, {c.GetPosition().Z:0.0}, {rose:0.00} m up");
            _jumpWatchT = 0; return;
        }
        if (Velocity.Y <= 0f && rose < .3f) { GD.Print($"[JUMP] stopped with no ceiling hit: vy {Velocity.Y:0.0}, {rose:0.00} m up, floor {IsOnFloor()}"); _jumpWatchT = 0; }
    }
    /// <summary>Solid ground within 0.15 m under the feet (the body's capsule cast down): the floor test flickers on block edges, steps and
    /// trunk tops, and a jump pressed then did nothing (autoplay jump_failed "rose 0.00 m").</summary>
    bool GroundNear()
    {
        // the body's own shapes first (riding: the horse's wider body rests on block step corners, "not on the floor" with the hero's narrow
        // capsule hanging over the gap; round 13 "[JUMP] refused: no ground ... air 0.97 s, vy -0.8" and mount_no_jump on a stepped trail)
        var kc = new KinematicCollision3D();
        if (TestMove(GlobalTransform, Vector3.Down * .25f, kc, .001f) && kc.GetNormal().Y > .2f) return true;
        if (GetWorld3D()?.DirectSpaceState is not { } space) return false;
        var q = SafeQuery(GlobalPosition, Vector3.Down * .25f);
        var r = space.CastMotion(q);
        return r.Length >= 2 && r[0] < 1f;
    }
    /// <summary>After the move: counts down the jump buffer; "perched" = not on the floor yet not falling (the capsule's round bottom
    /// resting on a block corner or a prop's edge, where the floor test fails and the hero neither falls nor walks off).</summary>
    void PerchTick(float dt, float y0)
    {
        _jumpBuf = Mathf.Max(0, _jumpBuf - dt);
        // held up off the floor by something: not falling this frame, or (round 3) bobbing in place on a rim or a trunk collider's edge, where
        // the depenetration moved the hero a centimetre a frame and the one-frame test never held; so also: hardly moved since the perch began
        bool held = !IsOnFloor() && !Swimming && !Flying && !_onLadder && !Mounted && Velocity.Y <= .1f && (IsOnWall() || GetSlideCollisionCount() > 0);
        bool still = Mathf.Abs(GlobalPosition.Y - y0) < .004f || _perchT > 0 && GlobalPosition.DistanceTo(_perchAt) < .12f;
        if (held && still) { if (_perchT == 0) _perchAt = GlobalPosition; _perchT += dt; } else _perchT = 0f;
        // perched a while with nothing pushing: slide off the edge (a nudge out along the contact, away from what holds us)
        if (_perchT > .35f && GetSlideCollisionCount() > 0)
        {
            var n = GetSlideCollision(0).GetNormal(); n.Y = 0;
            if (n.LengthSquared() > .01f) { var to = GlobalPosition + n.Normalized() * .06f; if (Fits(to)) GlobalPosition = to; }
        }
        // still held after 0.7 s (wedged on a counter under an awning, between posts and a ledge, on a prop's rim: the nudge has no way
        // out): set down on the nearest free spot beside it, level or a block lower first (autoplay round 2: a market stall counter, 2026-12-06)
        if (_perchT > .7f)
        {
            var p = GlobalPosition; bool free = Fits(p);
            for (float rr = .6f; rr <= 2.4f; rr += .6f)
                for (int i = 0; i < 12; i++)
                {
                    float a = i * Mathf.Tau / 12f; var o = new Vector3(Mathf.Cos(a) * rr, 0, Mathf.Sin(a) * rr);
                    foreach (float dy in new[] { 0f, -1f, 1f })
                    {
                        var q = p + o + Vector3.Up * dy;
                        if (!Fits(q) || free && SafeSpot(p, q).DistanceSquaredTo(q) > .01f) continue;   // (from a clear spot: only somewhere reachable in a straight line)
                        GlobalPosition = q; Velocity = Vector3.Zero; _perchT = 0; ResetPhysicsInterpolation(); return;
                    }
                }
            _perchT = 0;   // nowhere free: try again in a moment
        }
    }

    // ---------------------------------------------------------------- the void rescue and the buried lift (autoplay round 4, 2026-12-06)
    Vector3 _safeAt; bool _safeOk, _safeDungeon; float _safeT, _voidT, _buryT, _underT;
    /// <summary>The world's safety floor and edge walls (World.BuildBounds: the "Bounds" body).</summary>
    static bool IsBounds(GodotObject? o) => o is Node n && GodotObject.IsInstanceValid(n) && n.Name == "Bounds";
    /// <summary>Forget the last safe spot (a teleport: the old one belongs to another place).</summary>
    void ForgetSafeSpot() { _safeOk = false; _voidT = 0; }
    /// <summary>
    /// Every physics frame: remembers the last spot the hero stood on (every 0.5 s on the floor); falling with nothing at all below (no collider
    /// within 80 m) for half a second, or under the block world's bedrock, puts him back there with a short fade. And a hero inside solid
    /// blocks (a teleport onto a spot whose blocks came in later: a stamped structure, an edit) is lifted onto the top of the column.
    /// </summary>
    void VoidTick(float dt)
    {
        var p = GlobalPosition;
        // standing on the safety floor (its top; the world's edge walls are the same body and only push back)
        bool onBounds = false;
        for (int i = 0; i < GetSlideCollisionCount() && !onBounds; i++) { var c = GetSlideCollision(i); onBounds = c.GetNormal().Y > .5f && IsBounds(c.GetCollider()); }
        _safeT -= dt;
        if (_safeT <= 0 && IsOnFloor() && !onBounds && _underT <= 0 && !Swimming && !Flying && InBoat == null && !LoadScreen.Busy)
        {
            _safeT = .5f;
            if (Free(p, true)) { _safeAt = p; _safeOk = true; _safeDungeon = Dungeon.Active; }
        }
        if (_safeOk && _safeDungeon != Dungeon.Active) _safeOk = false;
        // buried in solid blocks (both the feet's and the chest's cells): onto the column's top
        _buryT -= dt;
        if (_buryT <= 0 && !Dungeon.Active && BlockWorld.Enabled)
        {
            _buryT = .25f;
            // round 13: the block data alone lifted heroes onto roofs in Oakhaven (an open door's cells, a jump's head in a ceiling block):
            // now the body's core capsule must really be inside the world's colliders too, and the lift goes to the first free spot above
            // (the first air gap: the room's floor, a cellar's), never the column's top
            // round 17: the collider test of round 13 (!Free) could never fire for the case this exists for: inside solid blocks there are no
            // faces (a chunk's collision is only its outer faces), so a hero placed in a hill whose chunk came in later stood in no collider
            // at all and fell through the hill's inside to the safety floor (pet phase, y -75). Full cubes only, three cells up the body.
            static bool Solid(Vector3 q) { byte id = BlockWorld.At(q); if (id == 0 || id == 255) return false; var d = Blocks.Def(id); return d.Solid && !d.IsFluid && d.Shape == ""; }
            if (Velocity.Y <= .5f && Solid(p + Vector3.Up * .5f) && Solid(p + Vector3.Up * .95f) && Solid(p + Vector3.Up * 1.4f))
            {
                float c0 = Mathf.Floor(p.Y / Blocks.Size) * Blocks.Size;
                for (float up = Blocks.Size; up <= 40f; up += Blocks.Size)
                {
                    var q = new Vector3(p.X, c0 + up + .05f, p.Z);
                    if (q.Y <= p.Y + .2f || Solid(q + Vector3.Up * .5f) || !Fits(q)) continue;
                    GD.Print($"[SAFE] buried at {p}: lifted to the first free spot {q.Y:0.0}"); Teleport(q, Rotation.Y); return;
                }
            }
        }
        // falling into the void
        bool floorless = !IsOnFloor() && !Flying && !Swimming && Velocity.Y < -6f;
        bool deep = p.Y < Blocks.MinY * Blocks.Size - 2f;
        bool nothing = false;
        if (floorless && !deep && GetWorld3D()?.DirectSpaceState is { } space)
        {
            // all the way down to below bedrock (the safety floor boxes): stepping off a sky island ~115 m above the land is a real fall,
            // not the void (autoplay round 5: an 80 m probe snapped a hero back to the island edge again and again)
            float reach = Mathf.Max(80f, p.Y - (Blocks.MinY * Blocks.Size - 50f));
            var q = PhysicsRayQueryParameters3D.Create(p + Vector3.Up * .5f, p + Vector3.Down * reach, 1);
            q.Exclude = new Godot.Collections.Array<Rid> { GetRid() }; q.HitBackFaces = true;
            var hit = space.IntersectRay(q);
            nothing = hit.Count == 0 || IsBounds(hit["collider"].AsGodotObject());   // (the safety floor is not ground)
            // 2026-12-06: solid blocks below us in the block world are a floor whose collision is being rebuilt (a dug block's chunk
            // re-meshing), not the void: BlockFloorGuard holds the hero on them (godot.log: "[SAFE] fell into the void" over and over at y -40)
            if (nothing && BlockSafety.SolidBelow(p, 400)) nothing = false;
        }
        // round 17: a hero that fell through the ground landed on the safety floor (y -75) and stood there for minutes: on a floor, so not
        // "floorless", and above the "deep" line. On the safety floor: back at once; far under the land and not on blocks (a cave floor,
        // a dug shaft are blocks): back after 1 s
        bool under = false;
        if (!Dungeon.Active && !Swimming && !Flying && InBoat == null && World.I != null && !LoadScreen.Busy)
        {
            float land = World.GroundAt(p.X, p.Z);   // (the land's own height: not a sky island's top above it)
            byte below = BlockWorld.At(p + Vector3.Down * .3f);
            bool onBlocks = below != 0 && below != 255 && Blocks.Def(below).Solid;
            // 2026-12-06 (the owner: "getting pulled from void over and over while mining"): the block world decides, not the land's height.
            // In a cave or a mine (air where the body is, blocks under it or over it) a hero is never "under the ground"; standing on
            // anything at all is not either (the safety floor is caught above as onBounds)
            under = p.Y < land - 20f && !onBlocks && !IsOnFloor() && !BlockSafety.Cave(p, HeroH);
        }
        _underT = under ? _underT + dt : 0f;
        bool now = onBounds || _underT >= 1f;
        _voidT = deep || floorless && nothing ? _voidT + dt : 0f;
        if (!now && _voidT < (deep ? .1f : .5f)) return;
        _voidT = 0; _underT = 0;
        // where to: under the land (a cave, a mine) a free spot on the blocks right here first, never up onto the surface while there is one
        // (the owner: "while mining underground i am clipping and spawning above ground"); then the last safe spot; the land's top last
        bool underLand = !Dungeon.Active && World.I != null && !deep && p.Y < World.GroundAt(p.X, p.Z) - 3f;
        Vector3? to = underLand ? FloorNear(p) : null;
        if (to == null && _safeOk && _safeAt.DistanceTo(p) < 600f) to = _safeAt;
        if (to == null && !Dungeon.Active) to = World.OnGround(p.X, p.Z, .6f);
        if (to == null) { Respawner.PlayerDied(); return; }   // a dungeon with no safe spot known: out to the resting place
        GD.Print($"[SAFE] fell into the void at {p} ({(onBounds ? "on the safety floor" : deep ? "under bedrock" : under ? "under the land, not in a cave" : "nothing below")}): back to {to.Value}");
        Ui.Flash(new Color(0, 0, 0));
        Teleport(to.Value + Vector3.Up * .1f, Rotation.Y);
        Ui.Note("You were pulled back from the void", new Color(.8f, .8f, 1f));
    }

    /// <summary>Usable as the "playing" test: the mouse captured, or the autoplay / AnimeTool bot pressing keys by code (BotKeys).</summary>
    public static bool InPlay => Input.MouseMode == Input.MouseModeEnum.Captured || BotKeys;

    // one query object reused (round 23 allocation cut: a new engine object and exclude array several times a second)
    PhysicsShapeQueryParameters3D? _safeQ;
    static float _capS = 1f;
    PhysicsShapeQueryParameters3D SafeQuery(Vector3 feet, Vector3 motion, bool core = false)
    {
        _safeQ ??= new PhysicsShapeQueryParameters3D { CollisionMask = 1, Exclude = new Godot.Collections.Array<Rid> { GetRid() } };
        float hs = HeroScale;   // the test shapes follow the hero's size (game.scale.hero); the height never under 2r on the way
        if (hs != _capS)
        {
            _capS = hs;
            _safeCap.Height = Mathf.Max(_safeCap.Height, 1.7f * hs); _safeCap.Radius = .38f * hs; _safeCap.Height = 1.7f * hs;
            _coreCap.Height = Mathf.Max(_coreCap.Height, 1.1f * hs); _coreCap.Radius = .26f * hs; _coreCap.Height = 1.1f * hs;
        }
        _safeQ.Shape = core ? _coreCap : _safeCap; _safeQ.Transform = new Transform3D(Basis.Identity, feet + Vector3.Up * (core ? CoreLift : SafeLift) * hs); _safeQ.Motion = motion;
        return _safeQ;
    }

    /// <summary>True when the hero's body fits with its feet at <paramref name="feet"/>: no world geometry inside it, and (2026-12-06) not
    /// inside solid blocks either. A chunk's collision is only its outer faces, so the middle of a hill or a mine's rock has no collider at
    /// all: the old test said "fits" there, and the unstick lift put a hero mining at y -40 into the rock over the tunnel (then the buried
    /// lift carried him to the surface).</summary>
    public bool Fits(Vector3 feet) => Free(feet, false) && !BlockSafety.BodyInRock(feet, HeroH);
    bool Free(Vector3 feet, bool core)
    {
        var space = GetWorld3D()?.DirectSpaceState; if (space == null) return true;
        foreach (var hit in space.IntersectShape(SafeQuery(feet, Vector3.Zero, core), 6))   // only the world counts: villagers or friends on layer 1 never make us "stuck"
            if (hit["collider"].AsGodotObject() is StaticBody3D) return false;
        return true;
    }

    /// <summary>The farthest point on the way from <paramref name="from"/> to <paramref name="to"/> the hero can reach
    /// without passing through a wall (both are feet positions).</summary>
    public Vector3 SafeSpot(Vector3 from, Vector3 to)
    {
        var space = GetWorld3D()?.DirectSpaceState; if (space == null) return to;
        var motion = to - from; if (motion.LengthSquared() < 1e-6f) return Fits(to) ? to : from;
        if (!Fits(from)) return Fits(to) ? to : from;   // already wedged: the cast can't start, so take the target if it is free
        var r = space.CastMotion(SafeQuery(from, motion));
        float safe = r.Length > 0 ? r[0] : 1f;
        if (safe >= 1f) return to;
        float len = motion.Length(); float back = Mathf.Min(safe, .05f / len);   // stop 5 cm short of the wall
        return from + motion * Mathf.Max(0f, safe - back);
    }

    /// <summary>Every 0.2 s: if the hero's body is inside solid geometry (a wall, the ground), lift it out to the nearest free spot.</summary>
    void UnstickTick(float dt)
    {
        _unstickT -= dt; if (_unstickT > 0) return; _unstickT = .2f;
        if (Mounted || Flying || InBoat != null) { _stuckT = 0; return; }
        var p = GlobalPosition;
        if (Free(p, true)) { _stuckT = 0; return; }   // the core is clear: touching a slope, a step edge or a wall is not stuck
        _stuckT += .2f; if (_stuckT < .2f) return;   // touching for one check is normal (sliding along a wall); twice in a row is stuck
        // straight up first (fell into the ground), then rings outward at the same height and a step up
        // 2026-12-06: up by at most a block and a bit before the rings (a hero wedged in a mine's wall went up through the tunnel's roof
        // into the rock over it, which had no collider, and on to the surface)
        for (float up = .25f; up <= 1.25f; up += .25f) if (Fits(p + Vector3.Up * up)) { Place(p + Vector3.Up * up); return; }
        for (float rr = .5f; rr <= 4f; rr += .5f)
            for (int i = 0; i < 12; i++)
            {
                float a = i * Mathf.Tau / 12f; var o = new Vector3(Mathf.Cos(a) * rr, 0, Mathf.Sin(a) * rr);
                if (Fits(p + o)) { Place(p + o); return; }
                if (Fits(p + o + Vector3.Up)) { Place(p + o + Vector3.Up); return; }
            }
        for (float up = 1.5f; up <= 6f; up += .25f) if (Fits(p + Vector3.Up * up)) { Place(p + Vector3.Up * up); return; }
        void Place(Vector3 q) { GlobalPosition = q; Velocity = Vector3.Zero; _stuckT = 0; ResetPhysicsInterpolation(); }
    }

    // ---------------------------------------------------------------- mining safety (2026-12-06)
    float _guardLog;
    /// <summary>
    /// After the move, every physics frame: the feet sank into a solid block (the block world's data says so) while its collision was not
    /// there: a chunk re-meshing after a dig, a frame's lag. The owner: "clipping through the ground while mining". Hold the hero on the
    /// block's top (the model eases over the correction, no pop) when there is room for the body over it. Allocation-free.
    /// </summary>
    void BlockFloorGuard(float y0)
    {
        if (!BlockWorld.Enabled || Flying || Swimming || _onLadder || InBoat != null || Velocity.Y > .5f || BlockWorld.I?.Area is not { } a) return;
        var p = GlobalPosition;
        int cx = Blocks.Cell(p.X), cy = Blocks.Cell(p.Y), cz = Blocks.Cell(p.Z);
        if (BlockStep.TopAt(a, cx, cy, cz, p.X, p.Z) is not float top) return;   // the feet in air, a fluid, a door: nothing to stand on
        float sunk = top - p.Y;
        // more than a hair in (standing puts the feet on the top), and only what one frame's fall or a lag spike sinks (a body deep in
        // rock is the buried lift's: VoidTick)
        if (sunk < .06f || sunk > Mathf.Max(.7f, y0 - p.Y + .15f)) return;
        float h = Mounted ? 1.7f : HeroH;
        if (BlockSafety.Rock(a, cx, Blocks.Cell(top + .3f), cz) || BlockSafety.Rock(a, cx, Blocks.Cell(top + h - .15f), cz)) return;   // no room over it
        GlobalPosition = new Vector3(p.X, top + .01f, p.Z);
        if (Velocity.Y < 0) Velocity = new Vector3(Velocity.X, 0, Velocity.Z);
        _stepEase.Add(top + .01f - p.Y);   // drawn from where it was, eased up (no pop)
        if (Game.PlayTime - _guardLog > 5) { _guardLog = (float)Game.PlayTime; GD.Print($"[SAFE] sank {sunk:0.00} m into the blocks at ({p.X:0.0}, {p.Y:0.0}, {p.Z:0.0}) with no collision there yet: held on top"); }
    }

    /// <summary>A spot to stand on the blocks near <paramref name="p"/> (same column first, then rings up to 3 cells out; down first, then
    /// up, 16 cells each way): the rescue target under the land, so a hero in a cave or mine stays in it. Null: none found.</summary>
    Vector3? FloorNear(Vector3 p)
    {
        if (BlockWorld.I?.Area is not { } a) return null;
        int cx = Blocks.Cell(p.X), cy = Blocks.Cell(p.Y), cz = Blocks.Cell(p.Z), need = Mathf.Max(1, Mathf.CeilToInt(HeroH * Blocks.Inv));
        for (int r = 0; r <= 3; r++)
            for (int dz = -r; dz <= r; dz++)
                for (int dx = -r; dx <= r; dx++)
                {
                    if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != r) continue;   // the ring only
                    for (int k = 0; k <= 32; k++)
                    {
                        int dy = k <= 16 ? -k : k - 16;   // 0, -1 .. -16, then +1 .. +16
                        int x = cx + dx, y = cy + dy, z = cz + dz;
                        if (!BlockSafety.Rock(a, x, y, z)) continue;
                        bool room = true; for (int u = 1; u <= need && room; u++) room = BlockSafety.Free(a, x, y + u, z);
                        if (!room) continue;
                        var q = new Vector3((x + .5f) * Blocks.Size, (y + 1) * Blocks.Size + .02f, (z + .5f) * Blocks.Size);
                        if (Free(q, false)) return q;
                    }
                }
        return null;
    }
}

/// <summary>
/// The block world's own answer to "is this a cave or the void" (2026-12-06): the hero's void rescue and the monsters' ground guard used
/// the land's height, so a hero mining 40 m down was "under the ground" and pulled back again and again. All allocation-free reads of the
/// block data (255 = not loaded counts as nothing).
/// </summary>
public static class BlockSafety
{
    /// <summary>A full solid cube (no slab, stair, door, fluid): what a body can never be inside.</summary>
    public static bool Rock(BlockArea a, int x, int y, int z) { byte id = a.Get(x, y, z); if (id == 0 || id == 255) return false; var d = Blocks.Def(id); return d.Solid && !d.IsFluid && d.Shape == ""; }
    /// <summary>Anything solid at all (a floor: slabs and stairs too).</summary>
    public static bool Solid(BlockArea a, int x, int y, int z) { byte id = a.Get(x, y, z); if (id == 0 || id == 255) return false; var d = Blocks.Def(id); return d.Solid && !d.IsFluid; }
    /// <summary>Room for a body: loaded and not solid.</summary>
    public static bool Free(BlockArea a, int x, int y, int z) { byte id = a.Get(x, y, z); if (id == 255) return false; if (id == 0) return true; var d = Blocks.Def(id); return !d.Solid || d.IsFluid; }

    /// <summary>The body (feet at <paramref name="feet"/>, <paramref name="h"/> tall) has its middle inside full solid cubes (its feet, waist or head).</summary>
    public static bool BodyInRock(Vector3 feet, float h)
    {
        if (!BlockWorld.Enabled || BlockWorld.I?.Area is not { } a) return false;
        int x = Blocks.Cell(feet.X), z = Blocks.Cell(feet.Z);
        return Rock(a, x, Blocks.Cell(feet.Y + .15f), z) || Rock(a, x, Blocks.Cell(feet.Y + h * .5f), z) || Rock(a, x, Blocks.Cell(feet.Y + h - .15f), z);
    }

    /// <summary>Solid blocks within <paramref name="cells"/> cells under <paramref name="p"/> (its column and four points 0.3 m round it).</summary>
    public static bool SolidBelow(Vector3 p, int cells)
    {
        if (!BlockWorld.Enabled || BlockWorld.I?.Area is not { } a) return false;
        int y0 = Blocks.Cell(p.Y), y1 = Mathf.Max(Blocks.MinY, y0 - cells);
        for (int i = 0; i < 5; i++)
        {
            float ox = i == 1 ? .3f : i == 2 ? -.3f : 0f, oz = i == 3 ? .3f : i == 4 ? -.3f : 0f;
            int x = Blocks.Cell(p.X + ox), z = Blocks.Cell(p.Z + oz);
            for (int y = y0; y >= y1; y--) if (Solid(a, x, y, z)) return true;
        }
        return false;
    }

    /// <summary>A roof: solid blocks within <paramref name="cells"/> cells over the head (feet <paramref name="p"/>, <paramref name="h"/> tall).</summary>
    public static bool Roof(Vector3 p, float h, int cells)
    {
        if (!BlockWorld.Enabled || BlockWorld.I?.Area is not { } a) return false;
        int x = Blocks.Cell(p.X), z = Blocks.Cell(p.Z), y0 = Blocks.Cell(p.Y + h);
        for (int y = y0; y <= y0 + cells && y <= Blocks.MaxY; y++) if (Solid(a, x, y, z)) return true;
        return false;
    }

    /// <summary>
    /// In a cave or a mine: the body's middle is in air (not inside rock), with a floor of blocks close under it or a roof over it. A body in
    /// a cave is never "under the ground" (the hero's void rescue, Enemy.GroundGuard).
    /// </summary>
    public static bool Cave(Vector3 p, float h = 1.5f)
    {
        if (!BlockWorld.Enabled || BlockWorld.I?.Area is not { } a) return false;
        int x = Blocks.Cell(p.X), z = Blocks.Cell(p.Z);
        if (Rock(a, x, Blocks.Cell(p.Y + h * .5f), z)) return false;
        return SolidBelow(p, Mathf.CeilToInt(8f * Blocks.Inv)) || Roof(p, h, Mathf.CeilToInt(48f * Blocks.Inv));
    }
}
