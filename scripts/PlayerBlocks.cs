using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The hero and the block world: build mode (Inputs.BuildMode, N) with a crosshair target and the chosen hotbar slot in hand (a block, furniture,
/// a tool item or the fishing rod: PlayerTools.cs Held): hold attack to dig (swings, chips and cracks; time from the block's hardness and the pickaxe or weapon as a tool), heavy attack
/// places the hotbar block (held: repeats every .2 s) with an outline preview (edges only, BlockFrame) that turns red where it cannot go. A 9-slot block hotbar (keys 1-9,
/// mouse wheel, D-pad left/right; Game.D.BuildBar). Stairs face the way you look, slabs go in the upper half when placed against a ceiling.
/// Swimming in water blocks, burning in lava, sliding on ice and frozen blocks, stepping up onto stairs and slabs.
/// </summary>
public partial class Player
{
    public static bool BuildMode;
    /// <summary>Tests aim here instead of at the crosshair (block x, y, z and the face normal).</summary>
    public static (Vector3I b, Vector3I n)? ForcedTarget;
    (Vector3I b, Vector3I n)? _bTarget; float _digT; Vector3I _digAt; float _placeCd, _placeRep; byte _rot;
    // A-01: the one aim answer (BlockAim) of the last drawn frame, the point it hit, and where the swing is aimed (yaw, pitch)
    (Vector3I b, Vector3I n, Vector3 hit)? _aim; ulong _aimFrame = ulong.MaxValue; Vector3 _bHit; float _swingYaw, _swingPitch; HeroPose? _pose; ulong _noEditMs;
    string _sel = ""; BlockFrame? _ghost; MeshInstance3D? _crack; StandardMaterial3D? _crackMat; ImageTexture[]? _cracks;
    float _fluidSpeed = 1f, _accelMul = 1f; float _lavaT; bool _wasWater;
    float _swingT, _swingCd, _swingHit; int _swingSerial, _avSwing; const float SwingTime = .42f;
    int _barSel; float _barRefresh, _nameT; string _barShown = ""; readonly bool[] _numDown = new bool[9];
    public string BlockSelected => _sel;

    /// <summary>Water, lava and ice before this frame's movement: speed and acceleration factors, swimming, lava burns.</summary>
    void BlockMove(float dt, ref Vector3 v)
    {
        _fluidSpeed = 1f; _accelMul = 1f; _onLadder = false;
        bool water = SwimMove(dt, ref v);   // water blocks and the smooth lakes: float, swim, dive, breath (PlayerSwim.cs, F-20)
        if (!BlockWorld.Enabled) return;
        string body = water ? "water" : BlockWorld.FluidAt(GlobalPosition + Vector3.Up * .9f);
        if (body == "lava")
        {
            // wading in lava: sink slowly, Jump rises; slower on the move
            v.Y += _gravity * dt * .85f;
            bool up = InPlay && Input.IsActionPressed(Inputs.Jump);
            v.Y = Mathf.MoveToward(v.Y, up ? Blocks.F("fluids.swim.rise", 3.2f) : -Blocks.F("fluids.swim.sink", 1.6f), 9f * dt);
            if (up && BlockWorld.FluidAt(GlobalPosition + Vector3.Up * 1.5f) == "" && IsOnWall()) v.Y = Mathf.Max(v.Y, JumpVelocity * .8f);   // climb out onto the bank
            _fluidSpeed = Blocks.F("fluids.swim.speed", .6f);
            {
                _lavaT -= dt; _fluidSpeed *= .5f;
                if (_lavaT <= 0) { _lavaT = .5f; TakeHit(new HitInfo { Damage = Blocks.F("fluids.lavaDps", 18) * .5f * (1 - Mathf.Clamp(Game.TS["res_fire"], -100, 75) / 100f), From = GlobalPosition + Vector3.Down, NoBlock = true, Type = "fire", Fire = true }); }
            }
        }
        if (IsOnFloor() && BlockWorld.SlipperyAt(GlobalPosition)) _accelMul = .12f;
        // ladders: inside a ladder cell, forward/jump climbs at 3 m/s, back descends, otherwise hold; no gravity while on it
        byte lad = Blocks.Id("ladder");
        if (lad != 0 && body == "" && (BlockWorld.At(GlobalPosition + Vector3.Up * .3f) == lad || BlockWorld.At(GlobalPosition + Vector3.Up * 1f) == lad))
        {
            bool cap = InPlay;
            bool upK = cap && (Input.IsActionPressed(Inputs.Forward) || Input.IsActionPressed(Inputs.Jump)) || DevClimb > 0, dnK = cap && Input.IsActionPressed(Inputs.Back) || DevClimb < 0;
            float cs = 3f * (1 + StatPipeline.Key("climbP") / 100f);   // F-25: climbing levels climb faster
            v.Y = upK ? cs : dnK ? -cs : 0f; _onLadder = true;
        }
        StepUp(v);
    }

    /// <summary>Walking into a ledge up to game.move.stepMax (a whole block, a stair, a slab): climbed like a stair, without jumping.</summary>
    void StepUp(Vector3 v)
    {
        FloorSnapLength = BlockStep.DownMax;   // walking off a block follows it down (no fall, no landing); a jump or a launch never snaps
        if (_onLadder) return;
        float h = Mounted ? 1.75f : HeroH * .97f;
        float up = BlockStep.StepUp(this, v, .42f, h);   // the shared step (monsters and pets use it too); the model and camera ease over it
        if (up > 0) { _stepEase.Add(up - _preLift); _preLift = 0; _preV = 0; return; }   // the part already risen before the step is not eased again
        // 2026-12-06 (bot step course: the model was drawn 0.93 m under the body as it crossed onto the block, legs inside it): a step
        // ahead lifts the drawn model before the body gets there (game.move.stepPre seconds of walking ahead), so it rises over the edge
        float hs = new Vector2(v.X, v.Z).Length(), goal = 0f;
        if (!Mounted && hs > 1f && BlockStep.Ahead(this, v, .42f, hs * Tune.F("move.stepPre", .14f), h, out float frac) is float rise and > 0)
        { float u = Mathf.Min(1f, frac * 1.3f); goal = rise * u * u * (3f - 2f * u); }   // full height a little before the edge (bot: at a sprint it had only reached 65%)
        float dt = (float)GetPhysicsProcessDeltaTime(), sm = Mathf.Max(.01f, Tune.F("move.stepPreSmooth", .03f));
        float w = 2f / sm, x = w * dt, e = 1f / (1f + x + .48f * x * x + .235f * x * x * x), ch = _preLift - goal, tmp = (_preV + w * ch) * dt;
        _preV = (_preV - w * tmp) * e; _preLift = goal + (ch + tmp) * e; if (Mathf.Abs(_preLift) < .002f && goal == 0) { _preLift = 0; _preV = 0; }
    }
    float _preLift, _preV;
    /// <summary>After the move: a walk off a ledge that the floor snap followed down eases the model down too (instead of a 1 m pop).</summary>
    void StepDown(float y0, bool wasFloor)
    {
        float drop = y0 - GlobalPosition.Y;
        if (wasFloor && IsOnFloor() && drop > .2f && drop <= BlockStep.DownMax + .05f) _stepEase.Add(-drop);
        else if (!_onLadder && !Swimming && !Flying && BlockWorld.Enabled) BlockStep.StickDown(this, wasFloor);   // rolled off a block edge: down like a stair, not a fall
    }
    StepEase _stepEase;
    /// <summary>How far the model is drawn below the body while easing over a step (negative: above, after a step down); shrinks to 0.</summary>
    internal float StepLift => _stepEase.Off - _preLift;   // (negative while the model rises ahead of a step: drawn above the body)

    /// <summary>Wall side (0 +X, 1 -X, 2 +Z, 3 -Z) for a ladder or door being placed: against the clicked wall, else the way the camera faces.</summary>
    byte WallSide(Vector3I n)
    {
        if (n.X != 0) return (byte)(n.X > 0 ? 1 : 0);
        if (n.Z != 0) return (byte)(n.Z > 0 ? 3 : 2);
        var f = -(GetViewport().GetCamera3D()?.GlobalTransform.Basis.Z ?? Vector3.Forward);
        return (byte)(Mathf.Abs(f.X) > Mathf.Abs(f.Z) ? (f.X > 0 ? 0 : 1) : (f.Z > 0 ? 2 : 3));
    }
    /// <summary>The block's meta for how it is placed: walls for ladders and doors, the look direction for stairs, upper/lower half for slabs, the log axis otherwise.</summary>
    byte PlaceMeta(string shape, Vector3I n) => shape switch
    {
        "ladder" or "door" => WallSide(n),
        // stairs face the way you look; against a ceiling or the upper half of a wall they hang upside down (meta & 4), like slabs go in the upper half
        "stairs" => (byte)(WallSide(Vector3I.Zero) | (UpperHalf(n) ? 4 : 0)),
        "slab" => (byte)(UpperHalf(n) ? 4 : 0),
        "post" => (byte)(n.X != 0 || n.Z != 0 ? 1 + WallSide(n) : 0),   // a torch on a wall leans out from it (1 + wall side), else it stands
        "chest" => (byte)(WallSide(Vector3I.Zero) ^ 1),                 // the latch faces you
        "fence" => 0,
        "gate" => WallSide(Vector3I.Zero),                              // A-25: a gate bars the way you look along
        "crop" => 0,
        _ => _rot,
    };
    /// <summary>Placing against a ceiling, or high on a wall (the aimed point in the upper half of the face).</summary>
    bool UpperHalf(Vector3I n)
    {
        if (n.Y < 0) return true; if (n.Y > 0) return false;
        if (ForcedTarget != null) return ForcedUpper;
        return AimNow() is { } t && t.hit.Y * Blocks.Inv - Mathf.Floor(t.hit.Y * Blocks.Inv) > .5f;   // the same aim answer the outline and the ghost show
    }
    /// <summary>Tests: with a ForcedTarget on a wall, place as if aimed at the upper half of the face.</summary>
    public static bool ForcedUpper;
    /// <summary>Tests (DevCapture blocks:stairs): the meta a block of this shape gets when placed against face n.</summary>
    internal byte DevPlaceMeta(string shape, Vector3I n) => PlaceMeta(shape, n);

    /// <summary>
    /// E on a door within reach opens/closes it (both halves swing, BlockUse.SetDoor; block changes sync in multiplayer), E on a chest opens its
    /// window; locked ones only for their owner. In build mode the rotate key locks or unlocks a door or chest you own.
    /// </summary>
    /// <summary>The crosshair is on a block Interact uses (a door, a chest, a Shadow Frame) within reach (ScanInteract: it outranks the focus).</summary>
    bool UsableBlockAimed()
    {
        if (!BlockWorld.Enabled || BlockWorld.I?.Area is not { } a) return false;
        if (Aim() is not { } t || (Blocks.Centre(t.b) - (GlobalPosition + Vector3.Up)).Length() > 3.6f) return false;
        byte id = a.Get(t.b.X, t.b.Y, t.b.Z); if (id == 0 || id == 255) return false;
        return BlockUse.IsDoor(id) || BlockUse.IsChest(id) || (ShadowGen.Frame != 0 && id == ShadowGen.Frame);
    }

    /// <summary>
    /// The aimed door / chest / frame outranks the thing InteractFocus picked by angle or facing, except a person standing nearer than
    /// that block: NPCs have no collider, so the crosshair passes through a guard onto the door behind her, and the door then took Interact
    /// from someone the hero faced at 1.6 m (autoplay round 7).
    /// </summary>
    bool BlockOutranks(Node3D? best)
    {
        if (!UsableBlockAimed()) return false;
        if (best is not Npc || Aim() is not { } t) return true;
        // a person within 2.2 m (flat) that the focus picked always keeps Interact: a guard standing in a doorway put the door block a
        // hair nearer than her middle (autoplay round 14, Guard Elsie Marrow at 1.5 m)
        if (new Vector2(best.GlobalPosition.X - GlobalPosition.X, best.GlobalPosition.Z - GlobalPosition.Z).Length() <= 2.2f) return false;
        float blockD = (Blocks.Centre(t.b) - (GlobalPosition + Vector3.Up)).Length(), npcD = (best.GlobalPosition + Vector3.Up - (GlobalPosition + Vector3.Up)).Length();
        return blockD < npcD - .3f;
    }

    bool BlockUseInput(bool captured)
    {
        if (!captured || !BlockWorld.Enabled || BlockWorld.I?.Area is not { } a) return false;
        if (Aim() is not { } t || (Blocks.Centre(t.b) - (GlobalPosition + Vector3.Up)).Length() > 3.6f) return false;
        byte id = a.Get(t.b.X, t.b.Y, t.b.Z); bool door = BlockUse.IsDoor(id), chest = BlockUse.IsChest(id);
        if (PlatformBlockUse(a, t.b, id) is { } platUsed) return platUsed;   // build platforms (BuildPlatform.cs): the platform menu
        if (SteadBlockUse(a, t.b, t.n, id) is { } steadUsed) return steadUsed;   // A-24..A-27 (Stead.cs): crops, tilling, gates, stations, home and party chests
        if (ShadowPortal.BlockUse(this, a, t.b, id) is { } portalUsed) return portalUsed;   // 2026-12-05 (ShadowPortal.cs): light a Shadow Portal frame
        if (!door && !chest) return false;
        if (InteractFocus.Current is Npc near && !BlockOutranks(near)) return false;   // a person nearer than the door takes the press (ScanInteract)
        var c = BlockUse.Anchor(a, t.b.X, t.b.Y, t.b.Z); bool locked = BlockUse.Locked(a, c), may = BlockUse.MayOpen(a, c, BlockUse.Me, BlockUse.Admin);
        bool canLock = BuildMode && BlockUse.MayLock(a, c, BlockUse.Me, BlockUse.Admin);
        bool pick = !BuildMode && BlockUse.CanLockpick(c, this); int picks = Game.D.Mats.GetValueOrDefault(Lockpick.Item);   // F-25: someone else's lock
        string what = door ? (BlockUse.IsOpen(id) ? "Close door" : "Open door") : "Open chest";
        string p = pick ? (picks > 0 ? $"[{Inputs.KeyOf(Inputs.Use)}] Pick the lock  ({picks} lockpick{(picks == 1 ? "" : "s")})" : "Locked: you need a lockpick")
            : may ? "[" + Inputs.KeyOf(Inputs.Use) + "] " + what + (locked ? " (locked)" : "") : "Locked" + (BlockUse.Owner(a, c) is { Length: > 0 } o ? " by " + o : "");
        if (canLock) p += "   [" + Inputs.KeyOf(Inputs.BlockRotate) + "] " + (locked ? "Unlock" : "Lock");
        if (Prompt == "") Prompt = p;
        if (canLock && Input.IsActionJustPressed(Inputs.BlockRotate))
        {
            if (BlockUse.Owner(a, c) == "") BlockUse.SetOwner(a, c, BlockUse.Me);
            BlockUse.SetLock(a, c, !locked); Ui.Note((locked ? "Unlocked: anyone may open it" : "Locked: only you can open it") , Ui.Dim);
            return true;
        }
        if (!Input.IsActionJustPressed(Inputs.Use)) return false;
        if (pick)
        {
            if (picks <= 0) { Ui.Note("Locked: you need a lockpick (Crafting > Blocks, or the merchant)", new Color(1, .6f, .5f)); Sfx.Play("lock", .6f, .7f); }
            else Ui.I?.OpenLockpick(c, door);
            return false;
        }
        if (door) { if (BlockUse.UseDoor(a, t.b.X, t.b.Y, t.b.Z, BlockUse.Me, BlockUse.Admin) is { } why) Ui.Note(why, new Color(1, .6f, .5f)); }
        else BlockUse.OpenChest(a, c);
        return false;
    }

    /// <summary>Build mode input (replaces attacking while it is on). Called every physics frame.</summary>
    float _toolSweepT;
    void BlockInput(float dt, bool captured)
    {
        if (captured && Input.IsActionJustPressed(Inputs.BuildMode))
        {
            BuildMode = !BuildMode;
            Ui.Note(BuildMode ? (Inputs.UsingPad
                ? $"Build mode: {Inputs.KeyOf(Inputs.Attack)} dig / use, {Inputs.KeyOf(Inputs.Heavy)} place, {Inputs.KeyOf(Inputs.BuildCycle)} / D-pad choose the slot (blocks, furniture, tools), {Inputs.KeyOf(Inputs.BuildBox)} Builder's Box"
                : $"Build mode: hold attack to dig, chop, till or cast, heavy attack to place, 1-9 / wheel choose the slot (blocks, furniture, tools), {Inputs.KeyOf(Inputs.BuildBox)} Builder's Box") : "Build mode off", UiTheme.Highlight);
        }
        // 2026-12-06: a tool that reached the pack (picked up, from a chest, a trade, home storage) goes to the Builder's Box (BuilderBox.cs)
        _toolSweepT -= dt; if (_toolSweepT <= 0) { _toolSweepT = .5f; BuilderBox.SweepTools(Game.D); }
        bool on = BuildMode && BlockWorld.Enabled && BlockWorld.I?.Area != null;
        if (on) BarInput(captured, dt);
        // what is in the hand (2026-12-05): always the chosen hotbar slot: a block or furniture (HeldLook.cs), the slot's tool item, the
        // fishing rod, or bare hands (an empty or blueprint slot). The build hotbar is the one source of what is held and used.
        string slotRaw = Bar[Math.Clamp(_barSel, 0, 8)];
        bool rodSlot = on && slotRaw == BuilderBox.RodKey;
        Fishing.BarRod = rodSlot && BuilderBox.RodReach && !Mounted && !Dead;   // Fishing.cs takes the rod out while this slot is chosen
        _av?.ShowTool(on && !Mounted ? SlotModel(slotRaw) : null);
        _swingT = Mathf.Max(0, _swingT - dt);
        FpTool.Tick(this, _av, on, _swingT > 0 ? 1f - _swingT / SwingTime : 0f, dt);   // 2026-12-05: first person: a small tool in the lower right instead of the hand's full-size one
        SteadTick(dt, captured);   // A-24 / A-25 / A-28 (Stead.cs): crops grow, the ranch runs, the design tools
        BlockHud(); bool lockUsed = BlockUseInput(captured);
        if (!on) { HideBlockFx(); _digT = 0; _swingCd = 0; _bTarget = null; SwingPose(false); ItemPlace.BarRelease(); return; }
        // furniture / a station on the chosen slot: ItemPlace shows its ghost and Heavy sets it down (build mode stays on, Attack still digs)
        string plMat = BuilderBox.PlOf(slotRaw) != null ? BuilderBox.MatOf(slotRaw) : "";
        if (plMat != "") ItemPlace.BarHold(plMat); else ItemPlace.BarRelease();
        // the fishing rod slot: Attack casts and reels (Fishing.cs), nothing is dug or placed
        if (rodSlot) { HideBlockFx(); _digT = 0; _swingCd = 0; _bTarget = null; _plDig = null; SwingPose(false); return; }
        // the bucket slot (2026-12-06): fill and pour, nothing is dug or placed
        if (slotRaw == BuilderBox.BucketKey) { HideBlockFx(); _digT = 0; _swingCd = 0; _bTarget = null; _plDig = null; SwingPose(_swingT > 0); BucketInput(captured || ForcedTarget != null); return; }
        if (DesignInput(dt, captured)) { _digT = 0; _swingCd = 0; SwingPose(false); return; }   // A-28 (BuildLibrary.cs): placing a saved design replaces dig / place
        if (captured && !lockUsed && plMat == "" && Input.IsActionJustPressed(Inputs.BlockRotate)) { _rot = (byte)((_rot + 1) % 3); Ui.Note("Placing along " + (_rot == 0 ? "up" : _rot == 1 ? "east-west" : "north-south"), Ui.Dim); }
        _placeCd = Mathf.Max(0, _placeCd - dt); _placeRep -= dt;
        // A-01: one aim answer for everything below (the one the last drawn frame showed: BlockAimFrame); tests force a cell instead
        if (ForcedTarget is { } ft) { _bTarget = ft; _bHit = Blocks.W(new Vector3(ft.b.X + .5f, ft.b.Y + .5f, ft.b.Z + .5f) + new Vector3(ft.n.X, ft.n.Y, ft.n.Z) * .5f); }
        else if (AimNow() is { } an) { _bTarget = (an.b, an.n); _bHit = an.hit; }
        else _bTarget = null;
        bool act = captured || ForcedTarget != null;
        bool dig = act && Input.IsActionPressed(Inputs.Attack);
        if (TreeInput(dt, dig)) { SwingPose(_swingT > 0); return; }   // the crosshair on a tree trunk: chop it (PlayerTools.cs, TreeChop.cs)
        if (PlacedDig(dt, dig, plMat != "")) { SwingPose(_swingT > 0); return; }   // 2026-12-05: the crosshair on furniture: dig knocks it loose (one small thing at a time)
        SwingPose(_swingT > 0 && _bTarget != null);
        if (_bTarget is not { } t)
        {
            HideBlockFx(); _digT = 0;
            if (dig) { _swingYaw = Rig?.Yaw ?? _modelYaw; _swingPitch = 0; DigSwing(dt, null); } else _swingCd = 0;   // swinging at the air
            return;
        }
        var a = BlockWorld.I!.Area!;
        ShowOutline(t.b, a.Get(t.b.X, t.b.Y, t.b.Z));
        // dig: hold attack; the pickaxe swings every SwingTime, chips fly at each blow
        byte id = a.Get(t.b.X, t.b.Y, t.b.Z);
        // A-07: no digging or building in a dungeon or the arena (the outline still shows what you point at; doors and chests still open)
        string? noEdit = BlockFx.NoEdit();
        if (noEdit != null)
        {
            if (_ghost != null && IsInstanceValid(_ghost)) _ghost.Visible = false; if (_crack != null && IsInstanceValid(_crack)) _crack.Visible = false;
            _digT = 0; _swingCd = 0;
            if (act && (Input.IsActionJustPressed(Inputs.Attack) || Input.IsActionJustPressed(Inputs.Heavy)) && Time.GetTicksMsec() - _noEditMs > 1500) { _noEditMs = Time.GetTicksMsec(); Ui.Note(noEdit, new Color(1, .6f, .5f)); Sfx.Play("hit", .3f, 1.7f); }
            return;
        }
        if (dig && id != 0 && id != 255)
        {
            if (t.b != _digAt) { _digAt = t.b; _digT = 0; }
            // 2026-12-06: a grass plant on the aimed top comes off first (BlockPlants: a quick swing, sometimes a seed), then the block digs
            if (t.n.Y > 0 && BlockPlants.Has(a, t.b))
            {
                FaceBlockAim(); _digT += dt; DigSwing(dt, null);
                if (_digT >= BlockPlants.CutTime) { BlockPlants.Cut(a, t.b, _bHit); _digT = 0; }
                return;
            }
            var def = Blocks.Def(id); var held = Held; float till = TillTime(a, t.b);   // a hoe on soil tills it (PlayerTools.cs)
            float need = !float.IsInfinity(till) ? till : ToolDb.DigTime(def, held) * (BlockWorld.I.Frozen(t.b.X, t.b.Y, t.b.Z) ? .5f : 1f) / DigMul(def) / (CorgiForm ? CorgiWorld.DigMul : 1f);   // what is held (ToolDb); F-24: mining / woodcutting levels dig faster
            bool locked = BlockUse.Protects(a, t.b.X, t.b.Y, t.b.Z) && !BlockUse.MayOpen(a, BlockUse.Anchor(a, t.b.X, t.b.Y, t.b.Z), BlockUse.Me, BlockUse.Admin);
            string? townMsg = TownZones.Deny(t.b.X, t.b.Z) ?? OnlineRules.DenyDig(a, t.b.X, t.b.Y, t.b.Z);   // F-18 town zone, F-44 no mining on the online server
            bool prot = a.Gen.Protected(t.b.X, t.b.Y, t.b.Z) || locked || townMsg != null;
            FaceBlockAim();   // the hero turns to the point under the reticle and the swing is pitched at it (it used to face the camera's way)
            if (float.IsInfinity(need) || prot)
            {
                if (townMsg != null) TownZones.Notify(townMsg);
                else if (_digT == 0)
                {
                    string whyNot = ToolDb.Why(def, held, Game.D);
                    Ui.Note(locked ? def.Name + " is locked: only its owner can break it" : !prot && whyNot != "" ? whyNot : def.Name + " cannot be broken", Ui.Dim);
                }
                _digT = .001f; DigSwing(dt, null);
            }
            else
            {
                _digT += dt; DigSwing(dt, t.b);
                if (_digT >= need && !float.IsInfinity(till)) { Farm.Till(a, t.b); ToolDb.Use(held, "till"); _digT = 0; _barRefresh = 0; }   // tilled with the hoe (it wears: Tools.cs)
                else if (_digT >= need)
                {
                    byte dm = a.GetMeta(t.b.X, t.b.Y, t.b.Z);
                    var doorCells = def.Shape == "door" ? BlockUse.DoorCells(a, t.b.X, t.b.Y, t.b.Z) : null;
                    var doorAnchor = def.Shape == "door" ? BlockUse.Anchor(a, t.b.X, t.b.Y, t.b.Z) : t.b;
                    bool yields = ToolDb.Yields(def, held);   // below the block's tier: no drop and no XP (docs/MINING.md)
                    bool dug = ToolDb.Dig(this, held, t.b, def);   // BlockFx.Dig + the held tool's wear and runes: Silk Touch, Fortune, Vein Miner (Tools.cs)
                    if (dug && yields) MinedBlock(t.b, def);   // F-24: mining / woodcutting XP and perks
                    if (dug) Stead.Dug(t.b, def, dm);   // A-24 / A-26: a crop gives its seed back, a forge what it held
                    if (dug && doorCells != null)   // the rest of the door goes too (no second drop)
                    {
                        foreach (var oc in doorCells) if (oc != t.b && Blocks.Def(a.Get(oc.X, oc.Y, oc.Z)).Shape == "door") BlockWorld.I.Change(oc.X, oc.Y, oc.Z, 0);
                        BlockUse.SetOwner(a, doorAnchor, "");
                    }
                    _digT = 0; _barRefresh = 0;
                }
                ShowCrack(t.b, Mathf.Clamp(_digT / need, 0, 1));
            }
        }
        else { _digT = 0; _swingCd = 0; if (_crack != null) _crack.Visible = false; }
        // place: heavy attack (held: again every .2 s, like Minecraft)
        if (plMat != "") { if (_ghost != null && IsInstanceValid(_ghost)) _ghost.Visible = false; return; }   // furniture: ItemPlace places it
        if (_sel == "")
        {   // a tool, an empty or a blueprint slot: nothing to place (no ghost); Heavy says why
            if (_ghost != null && IsInstanceValid(_ghost)) _ghost.Visible = false;
            if (act && Input.IsActionJustPressed(Inputs.Heavy) && !BuildLibrary.IsBarKey(slotRaw))
                Ui.Note(BuilderBox.IsToolKey(slotRaw) ? $"{BuilderBox.NameOf(slotRaw)} in hand: choose a block slot to place" : Owned().Any() ? "Nothing in this slot" : "No blocks in your pack", Ui.Dim);
            return;
        }
        var at = t.b + t.n;
        string shape = _sel == "" ? "" : Blocks.Def(Blocks.Id(_sel)).Shape;
        string? why = _sel == "" ? (Owned().Any() ? "Nothing in this slot" : "No blocks in your pack") : BuilderBox.Have(Blocks.Item(_sel)) <= 0 ? "None left in your pack" + (BuilderBox.AccessCached ? " or the Builder's Box" : "") : BlockFx.CanPlace(at.X, at.Y, at.Z) ?? PlacedItems.InCell(at);
        byte pm = PlaceMeta(shape, t.n);
        if (why == null && shape == "door") foreach (var (dc, _) in BlockUse.NewDoorCells(at, pm)) if (dc != at) why ??= BlockFx.CanPlace(dc.X, dc.Y, dc.Z);   // a door is Per wide and 2 m tall
        why ??= Stead.PlaceRule(_sel, at.X, at.Y, at.Z);   // A-24: seeds only on farmland
        ShowGhost(at, why == null, shape, pm);
        bool press = act && Input.IsActionJustPressed(Inputs.Heavy), hold = act && Input.IsActionPressed(Inputs.Heavy);
        if ((press || (hold && _placeRep <= 0)) && _placeCd <= 0)
        {
            _placeCd = Blocks.F("world.placeCooldown", .18f); _placeRep = press ? .3f : .2f;
            if (CorgiForm) { _placeCd = CorgiWorld.F("form", "placeCd", .07f); _placeRep = CorgiWorld.F("form", "placeRep", .08f); }   // the corgi form builds fast (PlayerCorgi.cs)
            if (why != null) { if (press) { if (TownZones.Deny(at.X, at.Z) != null) TownZones.Notify(why); else Ui.Note(why, new Color(1, .6f, .5f)); } }
            else
            {
                var bid = Blocks.Id(_sel);
                bool placed = BlockFx.Place(at.X, at.Y, at.Z, bid, pm);
                if (placed && shape == "door")
                {
                    var done = new List<Vector3I> { at };
                    foreach (var (dc, up) in BlockUse.NewDoorCells(at, pm))
                    {
                        if (dc == at) continue;
                        if (!BlockFx.Place(dc.X, dc.Y, dc.Z, bid, (byte)(pm | (up ? 4 : 0)))) { foreach (var u in done) BlockWorld.I.Change(u.X, u.Y, u.Z, 0); placed = false; break; }
                        done.Add(dc);
                    }
                }
                if (placed)
                {
                    BlockUse.Placed(a, at.X, at.Y, at.Z, BlockUse.Me);   // doors and chests: you own them (and may lock them)
                    NotePlaced(at);   // digging your own block back gives no mining XP (F-25 anti-spam)
                    LifeBuilt(at, bid);   // carpentry XP and its free-block perk (PlayerLife.cs, LifeSkillsHooks.cs)
                    Stead.Placed(at, bid);   // A-24: a planted crop starts to grow
                    BuilderBox.Take(Blocks.Item(_sel), 1); Game.Notify();   // from the pack, else the Builder's Box (BuilderBox.cs)
                    BlockFx.PlacePuff(at.X, at.Y, at.Z, bid); _swingT = .28f; _swingSerial++; FaceBlockAim(); _barRefresh = 0;
                }
            }
        }
    }

    float _plDigT; PlacedNode? _plDig;
    /// <summary>What Avatar.ShowTool gets for a hotbar slot: the block or furniture (HeldLook), the slot's tool item (in reach), the fishing
    /// rod, else bare hands (an empty hand: also a tool in the Builder's Box out of reach, a blueprint, an empty slot).</summary>
    string? SlotModel(string raw)
    {
        if (raw == BuilderBox.RodKey) return BuilderBox.RodReach ? "code:rod" : ToolDb.HeldModel(ToolDb.Hand);
        if (raw == BuilderBox.BucketKey) return Buckets.Owned && PlacedItems.ForItem("bucket") != null ? HeldLook.Tool("pl:bucket") : ToolDb.HeldModel(ToolDb.Hand);   // the bucket model in the hand
        if (BuilderBox.IsToolKey(raw)) return ToolDb.HeldModel(Held);
        string k = HeldLook.Key(raw);
        return k != "" ? HeldLook.Tool(k) : ToolDb.HeldModel(ToolDb.Hand);
    }
    /// <summary>
    /// 2026-12-05: furniture and small things under the reticle (nearer than the aimed block, PlacedItems.RayPick) are framed by their
    /// footprint; holding dig on one knocks it loose after a short while (longer for sturdier things, data/placeables.json hits) and it goes
    /// back to the pack, one small thing at a time. True = the aim is on furniture (no block outline, no block placing behind it).
    /// </summary>
    bool PlacedDig(float dt, bool dig, bool furnitureSlot)
    {
        if (BlockAim.Ray(GetViewport()) is not { } ray) { _plDig = null; return false; }
        float reach = Blocks.F("world.reach", 6f), lim = (BlockEye - ray.o).Length() + reach;
        if (_bTarget != null) lim = Mathf.Min(lim, (_bHit - ray.o).Length() + .02f);
        if (PlacedItems.RayPick(ray.o, ray.d, lim) is not { } pk) { _plDig = null; _plDigT = 0; return false; }
        var n = pk.n;
        if (furnitureSlot && !dig) { _plDig = null; _plDigT = 0; return false; }   // holding furniture: ItemPlace aims at its top
        if (_ghost != null && IsInstanceValid(_ghost)) _ghost.Visible = false; if (_crack != null && IsInstanceValid(_crack)) _crack.Visible = false;
        if (_outline == null || !IsInstanceValid(_outline)) { _outline = new BlockFrame(.006f) { Name = "BlockOutline", TopLevel = true }; AddChild(_outline); }
        var wf = n.WorldBox; _outline.Visible = true; _outline.Set(wf.GetCenter(), wf.Size, OutlineCore);
        if (n != _plDig) { _plDig = n; _plDigT = 0; }
        if (!dig) { _plDigT = 0; _swingCd = 0; return true; }
        _bHit = ray.o + ray.d * pk.t; FaceBlockAim();
        int hits = n.Def?.Hits ?? (int)PlacedItems.F("itemHits", 1);
        if (hits <= 0) { if (_plDigT == 0) Ui.Note($"The {PlacedItems.NameOf(n.R)} does not come loose by hitting: hold {Inputs.KeyOf(Inputs.Use)} to pick it up", Ui.Dim); _plDigT = .001f; DigSwing(dt, null); return true; }
        _plDigT += dt; DigSwing(dt, null);
        if (_plDigT >= Mathf.Max(.2f, hits * Tune.F("build.furnitureDig", .22f)))
        {
            _plDigT = 0; n.Wobble();
            if (PlacedItems.CannotTake(n.R) is { } why) Ui.Note(why, new Color(1f, .6f, .5f)); else PlacedItems.Take(n);
            _barRefresh = 0;
        }
        return true;
    }

    /// <summary>One pickaxe blow every SwingTime while digging: the chop clip (BuildSwing), then chips and a knock at the moment it lands.</summary>
    void DigSwing(float dt, Vector3I? b)
    {
        _swingCd -= dt;
        if (_swingCd <= 0) { _swingCd = SwingTime; _swingT = SwingTime; _swingSerial++; _swingHit = SwingTime * .45f; }
        if (_swingHit > 0)
        {
            _swingHit -= dt;
            if (_swingHit <= 0)
            {
                // the chips fly from the point under the reticle on the struck face (they used to come from the block's centre)
                Vector3? at = _bTarget is { } bt && b is { } bc && bt.b == bc ? _bHit + new Vector3(bt.n.X, bt.n.Y, bt.n.Z) * .04f : null;
                if (b is { } c) { BlockFx.Chip(c.X, c.Y, c.Z, at); BlockFx.Chip(c.X, c.Y, c.Z, at); Sfx.Play("hit", .32f, 1.2f); }
                else if (_bTarget != null) Sfx.Play("hit", .4f, 1.7f);   // a clink off something too hard
            }
        }
    }

    // ---------------------------------------------------------------- A-01: one aim answer, the swing aimed at it
    /// <summary>
    /// The aim answer everything uses: BlockAim.Target (the camera ray through the HUD reticle, reach from the eye), solved once per drawn
    /// frame after the camera has moved (BlockAimFrame, called by CameraRig) and read back by the physics frame, so the outline, the ghost,
    /// the block dug and the cell filled are the same answer the screen showed. Solved on the spot when no drawn frame did it (tests).
    /// </summary>
    (Vector3I b, Vector3I n, Vector3 hit)? AimNow()
    {
        ulong f = Engine.GetProcessFrames();
        if (_aimFrame == ulong.MaxValue || f < _aimFrame || f - _aimFrame > (_aimDrawn ? 1u : 0u)) { _aim = BlockAim.Target(GetViewport(), BlockEye, Blocks.F("world.reach", 6f)); _aimFrame = f; _aimDrawn = false; }
        return _aim;
    }
    bool _aimDrawn;
    /// <summary>Called by CameraRig at the end of every drawn frame (the camera is where the frame shows it): solves the aim and moves the
    /// outline and the ghost with it, so they never trail the reticle by a physics tick while the view turns or the hero walks.</summary>
    internal void BlockAimFrame()
    {
        _aimFrame = Engine.GetProcessFrames(); _aimDrawn = true;
        if (!BlockWorld.Enabled || BlockWorld.I?.Area is not { } a || Dead) { _aim = null; return; }
        _aim = BlockAim.Target(GetViewport(), BlockEye, Blocks.F("world.reach", 6f));
        if (!BuildMode || ForcedTarget != null) return;
        if (_aim is not { } t) { HideBlockFx(); return; }
        if (_bTarget is { } was && was.b == t.b && was.n == t.n) return;   // same block and face: the physics frame keeps it drawn
        if (_plDig != null && IsInstanceValid(_plDig)) return;   // framing furniture under the reticle (PlacedDig)
        ShowOutline(t.b, a.Get(t.b.X, t.b.Y, t.b.Z));
        if (_crack != null && IsInstanceValid(_crack)) _crack.Visible = false;
        if (_ghost != null && IsInstanceValid(_ghost) && _ghost.Visible)
        {
            if (BlockFx.NoEdit() != null) { _ghost.Visible = false; return; }
            var at = t.b + t.n; string shape = _sel == "" ? "" : Blocks.Def(Blocks.Id(_sel)).Shape;
            bool ok = _sel != "" && BlockFx.CanPlace(at.X, at.Y, at.Z) == null && PlacedItems.InCell(at) == null && (shape != "door" || BlockUse.NewDoorCells(at, PlaceMeta(shape, t.n)).All(dc => BlockFx.CanPlace(dc.c.X, dc.c.Y, dc.c.Z) == null));
            ShowGhost(at, ok, shape, PlaceMeta(shape, t.n));
        }
    }
    /// <summary>Turns the hero to the aimed point and pitches the swing at it (third person; in first person the body already faces the view).</summary>
    void FaceBlockAim()
    {
        var chest = GlobalPosition + Vector3.Up * 1.25f; var d = _bHit - chest; float flat = new Vector2(d.X, d.Z).Length();
        _swingYaw = flat > .3f ? Util.YawTo(d.X, d.Z) : Rig?.Yaw ?? _modelYaw;
        // the chop clip lands about 25 degrees below the horizon by itself: bend the back by the rest (data/tuning.json game build.swingBase / swingPitch)
        _swingPitch = Mathf.Clamp((Mathf.Atan2(d.Y, Mathf.Max(flat, .2f)) - Tune.F("build.swingBase", -.42f)) * Tune.F("build.swingPitch", .7f), -.7f, .8f);
        _modelYaw = _swingYaw;
    }
    /// <summary>Keeps the hero turned to the aimed block for the length of a pickaxe swing (called after the movement facing; Player.cs).</summary>
    void BlockSwingFacing() { if (BuildMode && _swingT > 0 && (_bTarget != null || _treeAim) && !(Rig?.FirstPerson ?? false)) _modelYaw = _swingYaw; }
    /// <summary>The pose layer over the clips (HeroPose: crouch and swing pitch), made on first use on the current skeleton.</summary>
    HeroPose? PoseLayer()
    {
        var sk = _av?.Skel; if (sk == null || !IsInstanceValid(sk)) return null;
        if (_pose == null || !IsInstanceValid(_pose) || _pose.GetParent() != sk) { _pose = new HeroPose { Name = "HeroPose" }; sk.AddChild(_pose); }
        return _pose;
    }
    void SwingPose(bool on)
    {
        if (!on && _pose == null) return;
        if (PoseLayer() is { } pl) pl.AimPitch = on && !(Rig?.FirstPerson ?? false) ? _swingPitch : 0f;   // first person: the view itself is pitched at the block (and the camera rides the head)
    }
    /// <summary>Plays the pickaxe swing on the model while one is running (called from AnimateAvatar).</summary>
    bool BuildSwing(Avatar a)
    {
        if (!BuildMode || _swingT <= 0) return false;
        bool fresh = _swingSerial != _avSwing; _avSwing = _swingSerial;
        return a.PlayAttack("chop", SwingTime * .45f, fresh) || a.PlayAttack("slam", SwingTime * .45f, fresh);
    }

    // ---------------------------------------------------------------- the block hotbar (Game.D.BuildBar: 9 keys, "" = empty slot)
    List<string> Bar
    {
        get
        {
            var b = Game.D.BuildBar ??= new(); Game.D.BuildBar = b;
            while (b.Count < 9) b.Add(""); if (b.Count > 9) b.RemoveRange(9, b.Count - 9);
            for (int i = 0; i < 9; i++) b[i] ??= "";
            return b;
        }
    }
    /// <summary>
    /// 2026-12-05: a block or furniture slot is cleared as soon as none is left in the pack and the Builder's Box (no dim placeholder); a tool
    /// slot stays until the tool item is gone (sold, scrapped; a worn-out one stays, it can be repaired), the rod slot while a rod is owned, a
    /// blueprint until its file is gone. Blocks owned but not on the bar fill the first empty slots (in build.order). Once per hero the
    /// tools of the pack are put on the free slots from the right (the old tool belt is gone).
    /// </summary>
    void RefreshBar()
    {
        var b = Bar;
        for (int i = 0; i < 9; i++)
        {
            if (b[i] == "") continue;
            if (BuildLibrary.IsBarKey(b[i])) { if (!BuildLibrary.BarExists(b[i])) b[i] = ""; continue; }   // a blueprint stays until its file is gone
            if (BuilderBox.IsToolKey(b[i])) { if (!BuilderBox.ToolExists(b[i])) b[i] = ""; continue; }      // a tool stays until it is gone
            if (BuilderBox.Count(BuilderBox.MatOf(b[i])) <= 0) b[i] = "";                                  // a block or furniture: none left anywhere
        }
        if (Game.D.HeldTool != BarToolsSeeded) SeedTools();
        bool bk = Buckets.Owned; if (bk && !_bucketHad) BarAddTool(BuilderBox.BucketKey); _bucketHad = bk;   // a first bucket (made, bought, or on load): onto a free slot
        foreach (var k in Owned()) { if (b.Contains(k) || b.Contains("*" + k)) continue; int e = b.IndexOf(""); if (e < 0) break; b[e] = k; }
    }
    const string BarToolsSeeded = "#bar";
    bool _bucketHad;
    /// <summary>
    /// The bucket in hand (the build hotbar's bucket slot, 2026-12-06: the owner, "to collect fluids with buckets they need to be in hand"):
    /// Use or Attack on a still water or lava source fills an empty bucket (the source becomes air: Buckets.Fill), on the face of an aimed
    /// block pours a full one there (Buckets.Pour, through the block change and the fluid sim). Nothing happens from the pack or by itself.
    /// </summary>
    void BucketInput(bool act)
    {
        if (Dead || Mounted || BlockWorld.I?.Area is not { } a) return;
        bool mine = Prompt == ""; string key = "[" + Inputs.KeyOf(Inputs.Use) + "] ";
        bool press = act && mine && (Input.IsActionJustPressed(Inputs.Use) || Input.IsActionJustPressed(Inputs.Attack));
        void Swung() { _swingT = .28f; _swingSerial++; FaceBlockAim(); }
        if (Buckets.HasEmpty && Buckets.SourceAim(this) is { } c && Buckets.FillPrompt(a, c) is { } fp)
        {
            bool can = fp.StartsWith("Fill");
            if (mine) Prompt = can ? key + fp : fp;
            if (can && press) { Buckets.Fill(a, c); Swung(); _barRefresh = 0; }
            return;
        }
        string full = Buckets.Full;
        if (full != "" && AimNow() is { } an && Buckets.PourPrompt(a, an.b, an.n) is { } pp)
        {
            if (mine) Prompt = key + pp;
            if (press) { Buckets.Pour(a, an.b, an.n); Swung(); _barRefresh = 0; }
            return;
        }
        if (mine) Prompt = full != "" ? GatherDb.Mat(full).Name + ": aim at a block to pour it" : Buckets.HasEmpty ? "Bucket: aim at a still water or lava source to fill it" : "";
    }
    /// <summary>Once per hero (PlayerStats.HeldTool marks it): the best pickaxe, axe, shovel and hoe and the fishing rod onto free slots, from slot 9 leftwards.</summary>
    void SeedTools()
    {
        var d = Game.D; ToolDb.Ensure(d); d.HeldTool = BarToolsSeeded;
        var keys = new List<string>();
        foreach (var kind in ToolDb.Kinds) if (ToolDb.Best(d, kind) is { } it) keys.Add(BuilderBox.ToolKey(it));
        if (BuilderBox.RodOwned) keys.Add(BuilderBox.RodKey);
        foreach (var k in keys) BarAddTool(k, true);
    }
    /// <summary>A new tool (forged, bought, seeded): onto the free slot furthest right, unless it is on the bar already (seeding: else over the
    /// rightmost block the bar filled in by itself). Returns the slot (1-9) or 0.</summary>
    public int BarAddTool(string key, bool overAuto = false)
    {
        var b = Bar; int at = b.IndexOf(key); if (at >= 0) return at + 1;
        at = b.LastIndexOf("");
        if (at < 0 && overAuto) at = b.FindLastIndex(x => x != "" && !x.StartsWith("*") && Blocks.Exists(x));
        if (at < 0) return 0;
        b[at] = key; _barRaw = null; return at + 1;
    }
    /// <summary>The Builder's Box window: choose a slot (0-8).</summary>
    public void SelectBarSlot(int i) { SelectSlot(i); _barRepick = false; _nameT = 2.5f; }
    /// <summary>The Builder's Box window's pad keys: the next (+1) or previous (-1) slot, empty ones too.</summary>
    public void BarStep(int dir) => SelectBarSlot(((_barSel + dir) % 9 + 9) % 9);
    /// <summary>The block a hotbar entry places ("" for an empty slot, a blueprint (BuildLibrary.Placing) or furniture (ItemPlace.BarHold)).</summary>
    static string SelOf(string k) => BuildLibrary.IsBarKey(k) || BuilderBox.IsPlKey(k) || BuilderBox.IsToolKey(k) ? "" : BuilderBox.Unpin(k);
    /// <summary>The Builder's Box and the pack (BuilderBox.Assign / AssignTool): puts a block ("*key"), furniture ("pl:mat") or a tool ("tool:uid", "rod") on slot (0-8; -1 = the chosen
    /// one, or the slot that already has it); "" clears the slot. Returns the slot (1-9) or 0.</summary>
    public int BarAssign(string key, int slot = -1)
    {
        var b = Bar;
        if (key == "") { if (slot >= 0 && slot < 9) b[slot] = ""; _barRaw = null; return 0; }
        string bare = BuilderBox.Unpin(key);
        int have = Array.FindIndex(b.ToArray(), x => BuilderBox.Unpin(x) == bare);
        if (slot < 0) slot = have >= 0 ? have : Math.Clamp(_barSel, 0, 8);
        if (have >= 0 && have != slot) b[have] = "";   // one slot per thing: it moves
        b[slot] = key; _barRaw = null; _barShown = ""; return slot + 1;
    }
    void SelectSlot(int i) { _barRepick = _barSel == Math.Clamp(i, 0, 8); if (!_barRepick) { _digT = 0; _swingCd = 0; } _barSel = Math.Clamp(i, 0, 8); _sel = SelOf(Bar[_barSel]); }
    // the hotbar entry chosen last frame (null = none yet / build mode left), the design a blueprint slot took out, a re-press of the same slot
    string? _barRaw; Design? _barDesign; bool _barRepick;
    /// <summary>
    /// A blueprint on the hotbar (Game.D.BuildBar entry "bp:<file>", set from the Build Library): choosing its slot takes the design out at
    /// once (ghost, quarter turns with the rotate key, Heavy sets it: DesignInput); choosing a block slot puts it away again. Attack puts it
    /// away too; pressing the slot's key again takes it out again.
    /// </summary>
    void BarBlueprint(string raw)
    {
        bool changed = raw != _barRaw, repick = _barRepick; _barRaw = raw; _barRepick = false;
        if (BuildLibrary.IsBarKey(raw))
        {
            if (!changed && !(repick && BuildLibrary.Placing == null)) return;
            if (BuildLibrary.FromBar(raw) is { } d)
            {
                if (!ReferenceEquals(BuildLibrary.Placing, d)) BuildLibrary.Rot = 0;
                BuildLibrary.Placing = d; _barDesign = d;
                Ui.Note($"{d.Name}: aim at a block, {Inputs.KeyOf(Inputs.Heavy)} places it, {Inputs.KeyOf(Inputs.BlockRotate)} turns it, {Inputs.KeyOf(Inputs.Attack)} puts it away", UiTheme.Highlight);
            }
            else Ui.Note("That blueprint file is gone", new Color(1, .6f, .5f));
        }
        else if (changed && _barDesign != null)
        {
            if (ReferenceEquals(BuildLibrary.Placing, _barDesign)) BuildLibrary.Placing = null;
            _barDesign = null;
        }
    }
    /// <summary>Build Library: puts a blueprint on the build hotbar (an empty slot, else the chosen one) or takes it off. Returns the slot (1-9) or 0.</summary>
    public int BarSetBlueprint(string key, bool on)
    {
        var b = Bar;
        if (!on) { for (int i = 0; i < 9; i++) if (b[i] == key) b[i] = ""; RefreshBar(); return 0; }
        int at = b.IndexOf(key); if (at >= 0) return at + 1;
        at = b.IndexOf(""); if (at < 0) at = Math.Clamp(_barSel, 0, 8);
        b[at] = key; _barRaw = null; return at + 1;
    }
    void BarInput(bool captured, float dt)
    {
        _barRefresh -= dt; if (_barRefresh <= 0) { _barRefresh = .25f; RefreshBar(); }
        if (captured)
        {
            for (int i = 0; i < 9; i++)
            {
                bool down = Input.IsPhysicalKeyPressed(Key.Key1 + i);
                if (down && !_numDown[i]) SelectSlot(i);
                _numDown[i] = down;
            }
            // 2026-12-05: the build actions (controller build layer, Inputs.BuildLayer: LB / D-pad left-right; keyboard: the wheel, or bind them)
            if (Input.IsActionJustPressed(Inputs.BuildPrev)) CycleSlot(-1);
            if (Input.IsActionJustPressed(Inputs.BuildNext) || Input.IsActionJustPressed(Inputs.BuildCycle)) CycleSlot(1);
            if (Input.IsActionJustPressed(Inputs.BuildPick)) PickAimed();
            if (Input.IsActionJustPressed(Inputs.BuildBox)) { Sfx.Play("chest_open", .6f); Ui.I?.OpenBuilderBox(); }
        }
        string raw = Bar[Math.Clamp(_barSel, 0, 8)]; _sel = SelOf(raw);
        BarBlueprint(raw);
        if (raw != _barShown) { _barShown = raw; _nameT = 2.5f; }
        _nameT = Mathf.Max(0, _nameT - dt);
    }
    /// <summary>Mouse wheel / D-pad in build mode: the next hotbar slot that holds a block (Ui and CameraRig forward wheel events here).</summary>
    public void CycleBlock(int dir)
    {
        RefreshBar(); var b = Bar;
        if (!b.Any(k => k != "")) { _barSel = ((_barSel + dir) % 9 + 9) % 9; _sel = ""; return; }
        int i = _barSel;
        if (dir == 0) { if (b[i] == "") dir = 1; else { _sel = SelOf(b[i]); return; } }
        for (int n = 0; n < 9; n++) { i = ((i + dir) % 9 + 9) % 9; if (b[i] != "") break; }
        _barSel = i; _sel = SelOf(b[i]);
    }
    /// <summary>The pad's slot buttons: every slot in turn, empty ones too (so a hand-set slot can be reached and the bar reads like a row).</summary>
    void CycleSlot(int dir)
    {
        SelectSlot(((_barSel + dir) % 9 + 9) % 9); _barRepick = false;
    }
    /// <summary>Pick block: the aimed block or furniture goes to the chosen slot (or the slot that has it is chosen). Only what you own.</summary>
    void PickAimed()
    {
        string mat = "";
        if (_plDig != null && IsInstanceValid(_plDig) && _plDig.R.Kind == "pl") mat = _plDig.R.Mat != "" ? _plDig.R.Mat : PlacedItems.Def(_plDig.R.Pl)?.Item ?? "";
        else if (_bTarget is { } t && BlockWorld.I?.Area is { } a && a.Get(t.b.X, t.b.Y, t.b.Z) is var id && id != 0 && id != 255)
        {
            var d = Blocks.Def(id); string drop = Blocks.DropItem(d.Drops is { Length: > 0 } dr && !dr.Contains(' ') && !dr.Contains(',') ? dr : d.Key);
            mat = Blocks.Exists(d.Key) && BuilderBox.Have(Blocks.Item(d.Key)) > 0 ? Blocks.Item(d.Key) : drop;
        }
        if (mat == "" || !BuilderBox.IsBuildMat(mat)) { Sfx.UiError(); return; }
        int at = Array.FindIndex(Bar.ToArray(), x => BuilderBox.MatOf(x) == mat);
        if (at >= 0) { SelectSlot(at); Sfx.Play("click"); return; }
        if (BuilderBox.Have(mat) <= 0) { Ui.Note($"No {GatherDb.Mat(mat).Name} in your pack" + (BuilderBox.AccessCached ? " or the Builder's Box" : ""), new Color(1, .6f, .5f)); Sfx.UiError(); return; }
        BarAssign(BuilderBox.KeyFor(mat), Math.Clamp(_barSel, 0, 8)); Sfx.Play("click");
    }
    static IEnumerable<string> Owned()
    {
        var order = new List<string>(); if (Blocks.Node("build.order") is { } o) foreach (var x in o.EnumerateArray()) order.Add(x.GetString() ?? "");
        foreach (var d in Blocks.Defs) if (d.Id != 0 && !d.IsFluid && !order.Contains(d.Key)) order.Add(d.Key);
        foreach (var k in order) if (BuilderBox.Have(Blocks.Item(k)) > 0) yield return k;
    }
    internal IReadOnlyList<string> HotbarKeys => Bar;
    internal int HotbarSel => _barSel;
    internal float HotbarNameT => _nameT;

    /// <summary>The hero's eye, where block reach is measured from.</summary>
    internal Vector3 BlockEye => GlobalPosition + Vector3.Up * 1.5f;
    /// <summary>The block under the reticle within reach (AimNow: this frame's one BlockAim answer, the camera ray through the reticle, reach from the eye).</summary>
    (Vector3I b, Vector3I n)? Aim() => AimNow() is { } t ? (t.b, t.n) : null;
    /// <summary>Whether the reticle is on a block within reach right now (the HUD lights the build reticle with it).</summary>
    internal bool AimHasBlock => BuildMode && _bTarget != null;
    /// <summary>This frame's build-mode target (block, face normal) for tests and captures; null when nothing is in reach.</summary>
    internal (Vector3I b, Vector3I n)? BlockTarget => BuildMode ? _bTarget : null;

    BuildHotbar? _bHud; CanvasLayer? _bLayer;
    /// <summary>The build-mode hotbar at the bottom centre (its own canvas layer above the HUD).</summary>
    void BlockHud()
    {
        if (_bHud == null || !IsInstanceValid(_bHud))
        {
            _bLayer = new CanvasLayer { Layer = 6 }; AddChild(_bLayer);
            _bHud = new BuildHotbar { P = this, MouseFilter = Control.MouseFilterEnum.Ignore };
            _bHud.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); _bLayer.AddChild(_bHud);
        }
        _bHud.Visible = BuildMode && BlockWorld.Enabled;
    }

    // ---------------------------------------------------------------- looks: the placement outline and the cracks
    /// <summary>Where the block would go: an outline only (the edges of the cell, tinted like the block; red where it cannot go), no
    /// solid preview cube. Slabs, posts and fences frame their own shape; a door frames its whole footprint (Per wide, 2 m tall).
    /// Drawn a little inside the cell, so it sits clear of the targeted block's outline next to it.</summary>
    void ShowGhost(Vector3I at, bool ok, string shape = "", byte meta = 0)
    {
        if (_ghost == null || !IsInstanceValid(_ghost)) { _ghost = new BlockFrame(-.04f) { Name = "PlaceOutline", TopLevel = true }; AddChild(_ghost); }
        _ghost.Visible = true;
        Vector3 lo = new(at.X, at.Y, at.Z), hi = lo + Vector3.One;   // the framed box in block units
        if (shape == "slab") { if ((meta & 4) != 0) lo.Y += .5f; else hi.Y -= .5f; }
        else if (shape is "post" or "fence") { lo.X += .35f; hi.X -= .35f; lo.Z += .35f; hi.Z -= .35f; if (shape == "post") hi.Y -= .2f; }
        else if (shape == "door")
            foreach (var (dc, _) in BlockUse.NewDoorCells(at, meta)) { lo = lo.Min(new Vector3(dc.X, dc.Y, dc.Z)); hi = hi.Max(new Vector3(dc.X + 1, dc.Y + 1, dc.Z + 1)); }
        var col = _sel != "" ? Blocks.Tint(Blocks.Def(Blocks.Id(_sel))) : Colors.White;
        _ghost.Set(Blocks.W((lo + hi) / 2f), (hi - lo) * Blocks.Size, ok ? col.Lerp(Colors.White, .55f) : new Color(1f, .3f, .22f));
    }
    void ShowCrack(Vector3I b, float k)
    {
        _cracks ??= MakeCracks();
        if (_crack == null || !IsInstanceValid(_crack))
        {
            _crackMat = new StandardMaterial3D { Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(0, 0, 0, .85f), Uv1Triplanar = true, Uv1WorldTriplanar = true, TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest };
            _crack = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.02f, 1.02f, 1.02f) }, MaterialOverride = _crackMat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, TopLevel = true };
            AddChild(_crack);
        }
        _crack.Visible = k > .02f; _crack.GlobalPosition = Blocks.Centre(b); _crack.Scale = Vector3.One * Blocks.Size;
        _crackMat!.AlbedoTexture = _cracks[Mathf.Clamp((int)(k * _cracks.Length), 0, _cracks.Length - 1)];
    }
    void HideBlockFx()
    {
        if (_ghost != null && IsInstanceValid(_ghost)) _ghost.Visible = false;
        if (_crack != null && IsInstanceValid(_crack)) _crack.Visible = false;
        if (_outline != null && IsInstanceValid(_outline)) _outline.Visible = false;
    }

    // the targeted block's outline: the same edge frame, a hair larger than the block so the bars do not fight its faces, pale core
    BlockFrame? _outline;
    static readonly Color OutlineCore = new(.95f, .93f, .85f);
    void ShowOutline(Vector3I b, byte id)
    {
        if (_outline == null || !IsInstanceValid(_outline)) { _outline = new BlockFrame(.006f) { Name = "BlockOutline", TopLevel = true }; AddChild(_outline); }
        _outline.Visible = true;
        // slabs: the outline hugs the half the slab fills
        Vector3 lo = new(b.X, b.Y, b.Z), hi = lo + Vector3.One;
        var a = BlockWorld.I?.Area; string shape = id != 0 && id != 255 ? Blocks.Def(id).Shape : "";
        if (shape == "slab" && a != null) { if ((a.GetMeta(b.X, b.Y, b.Z) & 4) != 0) lo.Y += .5f; else hi.Y -= .5f; }
        _outline.Set(Blocks.W((lo + hi) / 2f), (hi - lo) * Blocks.Size, OutlineCore);
    }
    /// <summary>Five crack stages, drawn once: random walks from the centre, more and longer each stage.</summary>
    static ImageTexture[] MakeCracks()
    {
        var res = new ImageTexture[5]; var rnd = new Random(7); const int N = 32;
        var img = Image.CreateEmpty(N, N, false, Image.Format.Rgba8); img.Fill(new Color(0, 0, 0, 0));
        for (int s = 0; s < 5; s++)
        {
            for (int line = 0; line < 3; line++)
            {
                float x = N / 2f, y = N / 2f, ang = (float)rnd.NextDouble() * Mathf.Tau;
                for (int k = 0; k < 6 + s * 3; k++) { ang += (float)(rnd.NextDouble() - .5) * 1.2f; x += Mathf.Cos(ang) * 1.3f; y += Mathf.Sin(ang) * 1.3f; int ix = ((int)x % N + N) % N, iy = ((int)y % N + N) % N; img.SetPixel(ix, iy, new Color(0, 0, 0, 1)); }
            }
            res[s] = ImageTexture.CreateFromImage((Image)img.Duplicate());
        }
        return res;
    }
}

/// <summary>
/// The build-mode block hotbar: 9 gothic slots at the bottom centre, each with a small textured block (iso cube in the block's top and side
/// materials), its count and key; the chosen slot is gold-framed and raised, the block's name fades above it, the keys line above that.
/// </summary>
public partial class BuildHotbar : Control
{
    public Player? P;
    static readonly Color Gold = new(.96f, .78f, .36f);
    public override void _Process(double delta) { if (Visible) QueueRedraw(); }

    public override void _Draw()
    {
        var p = P; if (p == null || !IsInstanceValid(p)) return;
        var sz = Size; float u = sz.X / 100f;
        float s = Mathf.Clamp(u * 4.2f, 40, 76), gap = Mathf.Max(4, u * .45f), w = 9 * s + 8 * gap, x0 = (sz.X - w) / 2, y0 = sz.Y - s - Mathf.Max(16, u * 1.6f);
        var font = ThemeDB.FallbackFont; int fs = Mathf.Max(11, (int)(u * .95f));
        var keys = p.HotbarKeys; int sel = p.HotbarSel;
        // a dark iron strip behind the slots
        var strip = new Rect2(x0 - gap * 1.6f, y0 - gap * 1.6f, w + gap * 3.2f, s + gap * 3.2f);
        DrawRect(strip, new Color(.03f, .025f, .03f, .58f)); DrawRect(strip, UiTheme.AccentSoft with { A = .5f }, false, 1f);
        for (int i = 0; i < 9; i++)
        {
            bool on = i == sel; var r = new Rect2(x0 + i * (s + gap), y0, s, s);
            if (on) r = new Rect2(r.Position - new Vector2(s * .06f, s * .14f), r.Size + new Vector2(s * .12f, s * .12f));
            DrawRect(r, UiTheme.Panel with { A = on ? .86f : .7f });
            DrawRect(r.Grow(-3), new Color(0, 0, 0, .28f), false, 1f);   // inner bevel
            DrawRect(r, on ? Gold : UiTheme.AccentSoft, false, on ? 2.5f : 1f);
            if (on)
            {
                float L = Mathf.Min(12, r.Size.X * .24f);
                foreach (var (c, dx, dy) in new[] { (r.Position, 1f, 1f), (new Vector2(r.End.X, r.Position.Y), -1f, 1f), (new Vector2(r.Position.X, r.End.Y), 1f, -1f), (r.End, -1f, -1f) })
                { DrawLine(c, c + new Vector2(dx * L, 0), Gold.Lightened(.2f), 3f); DrawLine(c, c + new Vector2(0, dy * L), Gold.Lightened(.2f), 3f); }
            }
            string k = i < keys.Count ? BuilderBox.Unpin(keys[i]) : "";   // ("*" = set by hand; a slot with none left is cleared: RefreshBar)
            if (k == BuilderBox.RodKey)
            {   // the fishing rod (2026-12-05)
                var mod = BuilderBox.RodReach ? Colors.White : new Color(1, 1, 1, .4f);
                ItemPreview.Draw(this, "", "fishing_rod", r.Grow(-r.Size.X * .14f), mod.A);
                if (ItemPreview.LabelsOn) { int nf = Mathf.Max(9, fs - 2); Txt(font, new Vector2(r.Position.X - gap * .5f, r.End.Y + nf + 1), ShortName("Fishing Rod", r.Size.X + gap, nf, font), nf, on ? Gold : UiTheme.Dim.Lightened(.25f), HorizontalAlignment.Center, r.Size.X + gap); }
            }
            else if (k == BuilderBox.BucketKey && Buckets.Shown is { Length: > 0 } bk)
            {   // the bucket slot (2026-12-06): the bucket Use pours (a full one) or fills, with how many buckets in all
                ItemPreview.Draw(this, "mat:" + bk, GatherDb.Mat(bk).Name, r.Grow(-r.Size.X * .14f));
                Txt(font, new Vector2(r.Position.X, r.End.Y - 4), Buckets.Count.ToString(), fs, Colors.White, HorizontalAlignment.Right, r.Size.X - 5);
                if (ItemPreview.LabelsOn) { int nf = Mathf.Max(9, fs - 2); Txt(font, new Vector2(r.Position.X - gap * .5f, r.End.Y + nf + 1), ShortName(GatherDb.Mat(bk).Name, r.Size.X + gap, nf, font), nf, on ? Gold : UiTheme.Dim.Lightened(.25f), HorizontalAlignment.Center, r.Size.X + gap); }
            }
            else if (k.StartsWith("tool:") && BuilderBox.ToolItem(k, out bool inBox) is { } ti)
            {   // a tool item (2026-12-05): its picture, durability bar, name; dim while it is in the Builder's Box out of reach
                float a = !inBox || BuilderBox.AccessCached ? 1f : .4f;
                ItemPreview.Draw(this, ItemPreview.ForItem(ti), Icons.ForItem("weapon", ti.Tool == "shovel" ? "spade" : ti.Tool == "hoe" ? "scythe" : "axe"), r.Grow(-r.Size.X * .08f), a);
                Durability.DrawBar(this, ti, r.Grow(-3));
                Txt(font, new Vector2(r.Position.X, r.End.Y - 4), "T" + ti.Tier, Mathf.Max(10, fs - 2), Durability.Broken(ti) ? new Color(1f, .55f, .45f) : Gold, HorizontalAlignment.Right, r.Size.X - 5);
                if (ItemPreview.LabelsOn) { int nf = Mathf.Max(9, fs - 2); Txt(font, new Vector2(r.Position.X - gap * .5f, r.End.Y + nf + 1), ShortName(ti.Name, r.Size.X + gap, nf, font), nf, on ? Gold : UiTheme.Dim.Lightened(.25f), HorizontalAlignment.Center, r.Size.X + gap); }
            }
            else if (k != "" && Blocks.Exists(k))
            {
                var d = Blocks.Def(Blocks.Id(k)); int n = BuilderBox.Have(Blocks.Item(k));   // the pack plus the Builder's Box when it is in reach
                var mod = n > 0 ? Colors.White : new Color(1, 1, 1, .4f);
                if (ItemPreview.Tex("mat:" + Blocks.Item(k), this) is { } pt) DrawTextureRect(pt, r.Grow(-r.Size.X * .08f), false, mod); else Icon(r.Grow(-r.Size.X * .17f), d);   // its rendered picture (ItemPreview.cs) once ready
                Txt(font, new Vector2(r.Position.X, r.End.Y - 4), n.ToString(), fs, n > 0 ? Colors.White : new Color(1f, .55f, .45f), HorizontalAlignment.Right, r.Size.X - 5);
                if (ItemPreview.LabelsOn) { int nf = Mathf.Max(9, fs - 2); Txt(font, new Vector2(r.Position.X - gap * .5f, r.End.Y + nf + 1), ShortName(d.Name, r.Size.X + gap, nf, font), nf, on ? Gold : UiTheme.Dim.Lightened(.25f), HorizontalAlignment.Center, r.Size.X + gap); }   // its short name under the slot
            }
            else if (BuilderBox.IsPlKey(k))
            {   // furniture (2026-12-05): its rendered picture, count, name
                string mat = k[3..]; int n = BuilderBox.Have(mat); var mod = n > 0 ? Colors.White : new Color(1, 1, 1, .4f);
                if (ItemPreview.Tex("mat:" + mat, this) is { } pt) DrawTextureRect(pt, r.Grow(-r.Size.X * .08f), false, mod); else DrawRect(r.Grow(-r.Size.X * .3f), GatherDb.Mat(mat).Col * mod);
                Txt(font, new Vector2(r.Position.X, r.End.Y - 4), n.ToString(), fs, n > 0 ? Colors.White : new Color(1f, .55f, .45f), HorizontalAlignment.Right, r.Size.X - 5);
                if (ItemPreview.LabelsOn) { int nf = Mathf.Max(9, fs - 2); Txt(font, new Vector2(r.Position.X - gap * .5f, r.End.Y + nf + 1), ShortName(BuilderBox.NameOf(k), r.Size.X + gap, nf, font), nf, on ? Gold : UiTheme.Dim.Lightened(.25f), HorizontalAlignment.Center, r.Size.X + gap); }
            }
            else if (BuildLibrary.IsBarKey(k))
            {   // a blueprint: its top-down picture and "BP"
                if (BuildLibrary.BarIcon(k) is { } tex) DrawTextureRect(tex, r.Grow(-r.Size.X * .16f), false);
                Txt(font, new Vector2(r.Position.X, r.End.Y - 4), "BP", Mathf.Max(10, fs - 1), Gold, HorizontalAlignment.Right, r.Size.X - 5);
                if (ItemPreview.LabelsOn && BuildLibrary.FromBar(k) is { } bpd) { int nf = Mathf.Max(9, fs - 2); Txt(font, new Vector2(r.Position.X - gap * .5f, r.End.Y + nf + 1), ShortName(bpd.Name, r.Size.X + gap, nf, font), nf, on ? Gold : UiTheme.Dim.Lightened(.25f), HorizontalAlignment.Center, r.Size.X + gap); }
            }
            Txt(font, r.Position + new Vector2(5, fs + 2), (i + 1).ToString(), Mathf.Max(10, fs - 2), on ? Gold : UiTheme.Dim, HorizontalAlignment.Left, -1);
        }
        // the chosen block's name, fading out; the keys and the pickaxe above
        string sk = sel < keys.Count ? keys[sel] : "";
        float nameY = y0 - s * .32f;
        if (p.HotbarNameT > 0 && sk != "" && BuilderBox.NameOf(sk) is { Length: > 0 } skName)
            Txt(font, new Vector2(0, nameY), skName, fs + 4, Gold with { A = Mathf.Clamp(p.HotbarNameT, 0, 1) }, HorizontalAlignment.Center, sz.X);
        // furniture on the chosen slot: why it cannot go where it is aimed (red), else how it is placed
        if (ItemPlace.BarHolding)
        {
            string fw = ItemPlace.BarWhy ?? "", fh = fw != "" ? fw : (BuilderBox.PlOf(sk)?.Small == true ? $"{Inputs.KeyOf(Inputs.Heavy)} set it down   ·   {(Inputs.UsingPad ? Inputs.KeyOf(Inputs.NudgeF) + " / " + Inputs.KeyOf(Inputs.NudgeL) + "..." : "arrow keys")} nudge a quarter block" : $"{Inputs.KeyOf(Inputs.Heavy)} set it down   ·   {Inputs.KeyOf(Inputs.BlockRotate)} turn   ·   hold {Inputs.KeyOf(Inputs.Sprint)} free");
            Txt(font, new Vector2(0, nameY + fs * 1.25f), fh, fs, fw != "" ? new Color(1f, .62f, .5f) : UiTheme.Highlight, HorizontalAlignment.Center, sz.X);
        }
        string hint = Inputs.UsingPad
            ? $"{Inputs.KeyOf(Inputs.Attack)} dig   ·   {Inputs.KeyOf(Inputs.Heavy)} place   ·   {Inputs.KeyOf(Inputs.BuildCycle)} / {Inputs.KeyOf(Inputs.BuildPrev)} {Inputs.KeyOf(Inputs.BuildNext)} slot   ·   {Inputs.KeyOf(Inputs.BlockRotate)} turn   ·   {Inputs.KeyOf(Inputs.BuildPick)} pick   ·   {Inputs.KeyOf(Inputs.BuildBox)} Builder's Box   ·   {Inputs.KeyOf(Inputs.View)} camera   ·   {Inputs.KeyOf(Inputs.BuildMode)} leave"
            : $"hold {Inputs.KeyOf(Inputs.Attack)} dig / chop   ·   {Inputs.KeyOf(Inputs.Heavy)} place   ·   1-9 / wheel slot   ·   {Inputs.KeyOf(Inputs.BuildPick)} pick   ·   {Inputs.KeyOf(Inputs.BuildBox)} Builder's Box (blocks, furniture, tools)   ·   {Inputs.KeyOf(Inputs.BlockRotate)} rotate   ·   {Inputs.KeyOf(Inputs.View)} first / third person   ·   {Inputs.KeyOf(Inputs.BuildMode)} leave";
        if (keys.All(x => x == "")) hint = "Nothing on the hotbar: dig some blocks, or put tools on it from the Builder's Box   ·   " + hint;
        if (Inputs.UsingPad) PadStrip(font, fs, nameY - fs * 2.3f, sz.X);   // the controller's build buttons as glyphs
        else Txt(font, new Vector2(0, nameY - fs * 1.9f), hint, fs, UiTheme.Dim.Lightened(.25f), HorizontalAlignment.Center, sz.X);
        ToolHud.Draw(this, p, font, fs, x0, y0, s);   // what the chosen slot puts in the hand, what the aimed block or tree needs (PlayerTools.cs)
    }

    /// <summary>
    /// 2026-12-05: with a controller, the build layer's buttons (Inputs.BuildLayer, rebindable in Settings > Controller) as a strip of
    /// button glyphs and words, centred above the hotbar: dig, place, slot, turn, pick, box, nudge (small things), camera, leave.
    /// </summary>
    void PadStrip(Font font, int fs, float y, float width)
    {
        bool small = ItemPlace.BarHolding && P != null && BuilderBox.PlOf(P.HotbarSel < P.HotbarKeys.Count ? P.HotbarKeys[P.HotbarSel] : "")?.Small == true;
        var items = new List<(string[] acts, string word)>
        {
            (new[] { Inputs.Attack }, "dig"), (new[] { Inputs.Heavy }, "place"), (new[] { Inputs.BuildCycle, Inputs.BuildPrev, Inputs.BuildNext }, "slot"),
            (new[] { Inputs.BlockRotate }, "turn"), (new[] { Inputs.BuildPick }, "pick"), (new[] { Inputs.BuildBox }, "box"),
        };
        if (small) items.Add((new[] { Inputs.NudgeF, Inputs.NudgeL }, "nudge"));
        items.Add((new[] { Inputs.View }, "camera")); items.Add((new[] { Inputs.BuildMode }, "leave"));
        float gh = fs * 1.35f, gapW = fs * 1.1f, total = 0;
        var parts = new List<(List<(string name, float w)> glyphs, string word, float ww)>();
        foreach (var (acts, word) in items)
        {
            var gl = new List<(string name, float w)>();
            foreach (var a in acts) { string code = Inputs.PadCodeNow(a); if (code == "") continue; string nm = Inputs.PadName(code); gl.Add((nm, PadGlyphs.Width(nm, gh))); }
            if (gl.Count == 0) continue;
            float ww = font.GetStringSize(word, HorizontalAlignment.Left, -1, fs).X;
            parts.Add((gl, word, ww)); total += gl.Sum(g => g.w + 3) + 4 + ww + gapW;
        }
        if (parts.Count == 0) return;
        total -= gapW; float x = (width - total) / 2f;
        DrawRect(new Rect2(x - 10, y - gh * .5f - 4, total + 20, gh + 8), new Color(.03f, .025f, .03f, .55f));
        foreach (var (gl, word, ww) in parts)
        {
            foreach (var (nm, w) in gl) { PadGlyphs.Draw(this, new Rect2(x, y - gh * .5f, w, gh), nm, Inputs.PadStyle); x += w + 3; }
            x += 4; Txt(font, new Vector2(x, y + fs * .38f), word, fs, UiTheme.Dim.Lightened(.35f), HorizontalAlignment.Left, -1); x += ww + gapW;
        }
    }

    /// <summary>A name shortened with an ellipsis to fit w pixels.</summary>
    static string ShortName(string s, float w, int size, Font f)
    {
        if (f.GetStringSize(s, HorizontalAlignment.Left, -1, size).X <= w) return s;
        while (s.Length > 1 && f.GetStringSize(s + "…", HorizontalAlignment.Left, -1, size).X > w) s = s[..^1];
        return s.TrimEnd() + "…";
    }
    void Txt(Font f, Vector2 at, string t, int size, Color c, HorizontalAlignment al, float width)
    {
        DrawStringOutline(f, at, t, al, width, size, 5, new Color(0, 0, 0, c.A * .9f));
        DrawString(f, at, t, al, width, size, c);
    }

    static (Texture2D? tex, Color col) Look(BlockDef d, Blocks.Face face)
    {
        var m = Blocks.Material(d, face) as BaseMaterial3D; var col = m?.AlbedoColor ?? Blocks.Tint(d);
        return (m?.AlbedoTexture, new Color(col, Mathf.Max(.55f, col.A)));
    }
    /// <summary>A small isometric block in its own textures (slabs half height); torches and fences get their own little drawings.</summary>
    void Icon(Rect2 r, BlockDef d)
    {
        var c = r.GetCenter(); float h = r.Size.X * .5f;
        if (d.Shape == "post")
        {
            DrawRect(new Rect2(c.X - h * .1f, c.Y - h * .2f, h * .2f, h * 1.1f), new Color(.42f, .29f, .17f));
            DrawCircle(c + new Vector2(0, -h * .38f), h * .26f, new Color(1f, .55f, .18f, .9f));
            DrawCircle(c + new Vector2(0, -h * .45f), h * .14f, new Color(1f, .9f, .55f));
            return;
        }
        if (d.Shape == "fence")
        {
            var (_, fc) = Look(d, Blocks.Face.Side);
            foreach (float px in new[] { -.6f, .6f }) DrawRect(new Rect2(c.X + px * h - h * .13f, c.Y - h * .8f, h * .26f, h * 1.6f), fc.Darkened(.1f));
            foreach (float py in new[] { -.45f, .2f }) DrawRect(new Rect2(c.X - h * .8f, c.Y + py * h, h * 1.6f, h * .18f), fc);
            return;
        }
        if (d.Shape == "stairs") { Cube(c + new Vector2(0, h * .2f), h * .8f, .5f, d); Cube(c + new Vector2(-h * .25f, -h * .3f), h * .5f, 1f, d); return; }   // a slab with a step on the back
        Cube(c, h, d.Shape == "slab" ? .5f : 1f, d);
    }
    /// <summary>An isometric block centred at c (half-size h), k = height fraction (slabs .5).</summary>
    void Cube(Vector2 c, float h, float k, BlockDef d)
    {
        float drop = h * (1 - k);
        Vector2 top = c + new Vector2(0, -h + drop), rt = c + new Vector2(h * .87f, -h * .5f + drop), lt = c + new Vector2(-h * .87f, -h * .5f + drop), mid = c + new Vector2(0, drop);
        Vector2 bot = c + new Vector2(0, h), rb = c + new Vector2(h * .87f, h * .5f), lb = c + new Vector2(-h * .87f, h * .5f);
        var (tt, tc) = Look(d, Blocks.Face.Top); var (st, sc) = Look(d, Blocks.Face.Side);
        Face(new[] { top, rt, mid, lt }, tt, tc, 1f, 1f);
        Face(new[] { lt, mid, bot, lb }, st, sc, .74f, k);
        Face(new[] { mid, rt, rb, bot }, st, sc, .56f, k);
        var edge = new Color(0, 0, 0, .55f);
        DrawPolyline(new[] { top, rt, rb, bot, lb, lt, top }, edge, 1.2f); DrawLine(mid, lt, edge, 1f); DrawLine(mid, rt, edge, 1f); DrawLine(mid, bot, edge, 1f);
    }
    void Face(Vector2[] pts, Texture2D? tex, Color col, float shade, float vSpan)
    {
        var cc = new Color(col.R * shade, col.G * shade, col.B * shade, col.A); var cols = new[] { cc, cc, cc, cc };
        if (tex == null) { DrawPolygon(pts, cols); return; }
        float t = .3f; var uvs = new[] { new Vector2(0, 0), new Vector2(t, 0), new Vector2(t, t * vSpan), new Vector2(0, t * vSpan) };
        DrawPolygon(pts, cols, uvs, tex);
    }
}

/// <summary>
/// A wireframe box for build mode (the targeted block's outline and the outline where a block would go): the 12 edges as thin unshaded
/// bars, a dark rim with a coloured core on its outer corner, so it reads on light and dark blocks from any side. Edges only, never a
/// filled cube. Bar thickness stays the same whatever size the box is (each bar is a unit cube stretched along its edge).
/// pad: how far (in blocks) the edges sit outside the box (negative: inside it).
/// </summary>
public partial class BlockFrame : Node3D
{
    static BoxMesh? _unit; static StandardMaterial3D? _dark;
    readonly MeshInstance3D[] _rims = new MeshInstance3D[12], _cores = new MeshInstance3D[12];
    readonly StandardMaterial3D _core;
    readonly float _pad;
    Vector3 _size = new(-1, -1, -1);
    const float RimW = .034f, CoreW = .014f, CoreOut = .012f;   // in blocks (times Blocks.Size)

    public BlockFrame() : this(.006f) { }
    public BlockFrame(float pad)
    {
        _pad = pad;
        _unit ??= new BoxMesh { Size = Vector3.One };
        _dark ??= new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(.02f, .02f, .03f, .8f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha };
        _core = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.White, RenderPriority = 1 };
        for (int i = 0; i < 12; i++)
        {
            _rims[i] = new MeshInstance3D { Mesh = _unit, MaterialOverride = _dark, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }; AddChild(_rims[i]);
            _cores[i] = new MeshInstance3D { Mesh = _unit, MaterialOverride = _core, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }; AddChild(_cores[i]);
        }
    }

    /// <summary>Frames a box: centre and size in world metres, core = the colour of the inner line.</summary>
    public void Set(Vector3 centre, Vector3 size, Color core)
    {
        GlobalPosition = centre;
        if (_core.AlbedoColor != core) _core.AlbedoColor = core;
        if (size.IsEqualApprox(_size)) return; _size = size;
        float s = Blocks.Size, rim = RimW * s, cw = CoreW * s, co = CoreOut * s;
        var h = size / 2f + Vector3.One * (_pad * s);
        h = new Vector3(Mathf.Max(h.X, rim), Mathf.Max(h.Y, rim), Mathf.Max(h.Z, rim));   // a very thin box still shows as a box
        int i = 0;
        for (int axis = 0; axis < 3; axis++)
            foreach (var (u, v) in new[] { (-1f, -1f), (-1f, 1f), (1f, -1f), (1f, 1f) })
            {
                Vector3 p, len;
                if (axis == 0) { p = new Vector3(0, u * h.Y, v * h.Z); len = new Vector3(h.X * 2, 0, 0); }
                else if (axis == 1) { p = new Vector3(u * h.X, 0, v * h.Z); len = new Vector3(0, h.Y * 2, 0); }
                else { p = new Vector3(u * h.X, v * h.Y, 0); len = new Vector3(0, 0, h.Z * 2); }
                // the core sits on the outer corner of the dark bar, so both show from any side
                var outward = new Vector3(axis == 0 ? 0 : Mathf.Sign(p.X), axis == 1 ? 0 : Mathf.Sign(p.Y), axis == 2 ? 0 : Mathf.Sign(p.Z)) * co;
                _rims[i].Position = p; _rims[i].Scale = Bar(len, rim);
                _cores[i].Position = p + outward; _cores[i].Scale = Bar(len, cw);
                i++;
            }
    }
    static Vector3 Bar(Vector3 len, float w) => new(len.X > 0 ? len.X + w : w, len.Y > 0 ? len.Y + w : w, len.Z > 0 ? len.Z + w : w);
}
