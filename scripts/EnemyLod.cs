using Godot;

namespace TwinRealms;

/// <summary>
/// Monster level of detail by distance and on-screen size (data/perf.json "monsterLod"; on false = the old path: every mixer, skeleton
/// modifier, procedural animal and gait layer runs every frame).
///  - Animation: the skinned bodies' AnimationPlayer (a .glb model's, or a character-model foe's "Anim") and their Skeleton3D modifiers
///    (EnemyLook, HeadLook, BodyShape, ...) are switched to manual and advanced here, once per drawn frame, with the summed time:
///    near every frame, mid every midEvery-th, far every farEvery-th; out of the picture (the idle LOD's margin test, enemies.viewMargin)
///    no pose at all while the time is kept and caught up when it comes back. Procedural animals (CreatureModel.LodEvery) and the gait
///    layer's bob and lean (EnemyGait.cs) step at the same rate. The distance is scaled by the body's height (sizeRef / height, clamped
///    to sizeMin..sizeMax): a big golem stays detailed farther, a rat drops sooner. Bosses, their own-brained bodies, dev checks
///    (Enemy.NoLod) and pet bodies always run every frame.
///  - Far mesh: a procedural animal (not a flier) gets one merged far version past farMeshAt metres (scaled up for big bodies), the parts
///    fading out over farMeshFade (CreatureModel.AddFar); past it the animal's pose is not updated at all.
/// The tier is looked at every checkEvery frames per monster (spread over frames); a monster that comes on screen is posed again at
/// once at its next look, and the view margin keeps the edge of the screen covered meanwhile.
/// </summary>
public partial class Enemy
{
    /// <summary>Pose updates: 1 every frame, n every n-th frame, 0 none (out of the picture), -1 not drawn (asleep, hidden).</summary>
    int _alEvery = 1, _alN;
    float _alAcc, _glAcc; int _glN; ulong _alChk; bool _alManual, _alFarSkip;
    Node3D? _alBody; AnimationPlayer? _alAp; Skeleton3D? _alSk;
    static SceneTree? _alTree;

    static bool MonsterLodOn => PerfCfg.On("monsterLod.on", true);

    /// <summary>
    /// The body's pose is held on purpose right now: out of the picture (tier 0), not drawn (-1), a procedural animal past its far version
    /// or not stepping, or the whole body stopped (an idle one out of view, enemies.offViewStill). Checks of "is it animating" skip these.
    /// </summary>
    /// <summary>Dev checks (AutoPlayDetect): the AI state, the pose rate (1 every frame, n every n-th, 0 none, -1 not drawn) and the mixer mode.</summary>
    public string LodDebug => $"state {_state}, pose every {_alEvery}{(_alManual ? " (manual)" : "")}, mixer {(_alAp == null ? "-" : IsInstanceValid(_alAp) ? (_alAp.Active ? (_alAp.IsPlaying() ? "playing " + _alAp.CurrentAnimation : "stopped") : "inactive") : "freed")}, body {(_bodyRun ? "runs" : "stopped")}, thought {ThinkAge} ticks ago{(_alAp != null && IsInstanceValid(_alAp) && _alAp.IsPlaying() ? $", clip at {_alAp.CurrentAnimationPosition:0.00}/{_alAp.CurrentAnimationLength:0.00} x{_alAp.SpeedScale:0.##}" : "")}";
    public bool PoseHeld => !_bodyRun || (_alManual && _alEvery <= 0) || _alFarSkip || (_cm != null && IsInstanceValid(_cm) && _cm.LodEvery <= 0);

    /// <summary>From _Ready of a monster in the registry: the one frame hook (all monsters are driven from it) is connected once.</summary>
    void AnimLodHook()
    {
        if (_alTree != null || PetBody) return;
        _alTree = GetTree(); _alTree.ProcessFrame += AnimLodFrame;
    }

    static void AnimLodFrame()
    {
        var tree = _alTree; if (tree == null || !IsInstanceValid(tree.Root)) return;
        if (tree.Paused) return;   // (the monsters are pausable: their mixers stood still in a pause before too)
        using var _prof = Prof.Scope(Prof.Enemies);
        float dt = (float)tree.Root.GetProcessDeltaTime();
        bool on = MonsterLodOn && !NoLod;
        var cam = tree.Root.GetCamera3D(); if (cam != null && !IsInstanceValid(cam)) cam = null;
        ulong f = Engine.GetProcessFrames();
        foreach (var e in All) if (IsInstanceValid(e) && e.IsInsideTree()) e.AnimLod(on && cam != null, dt, cam, f);
    }

    /// <summary>Bodies that always animate at full rate (bosses and the own-brained bodies with their own clocks).</summary>
    bool AlExempt => Def.Boss || Scarletta || IsRaid || Duelist || IsShade || Proxy || IsDummy || PetBody;

    // ---- stall watch (round 12: a Wraith stood 20 s in Recover with its Attack clip still "playing": its brain had stopped, not its pose)
    ulong _physFrame; float _stallT; bool _stallTold;
    /// <summary>Physics ticks since this monster last thought (0 = this tick).</summary>
    public ulong ThinkAge => _physFrame == 0 ? 0 : Engine.GetPhysicsFrames() - _physFrame;
    /// <summary>
    /// Every drawn frame (from the frame hook, which runs whatever the monster's own processing is): a monster on show that has not thought
    /// for 2 s with no Soul Cube holding it and no pool wait is logged once (with why); one left "being caught" by a cube that is gone is let go.
    /// </summary>
    void StallWatch(float dt)
    {
        // !CanProcess / !IsVisibleInTree: the whole overworld is paused and hidden while in a dungeon or lair (round 13: ~90 false reports)
        if (Dead || PetBody || IsDummy || Puppet || !Active || !IsVisibleInTree() || !CanProcess() || _physFrame == 0 || ThinkAge < 30) { _stallT = 0; return; }
        _stallT += dt; if (_stallT < 2f) return; _stallT = 0;
        if (_bodyWait || IsQueuedForDeletion()) return;   // paused on purpose
        foreach (var n in GetTree().GetNodesInGroup("soulcubes")) if (n is SoulCube c && IsInstanceValid(c) && c.Target == this && !c.IsQueuedForDeletion()) return;   // a cube holds it
        string why = $"physics {(IsPhysicsProcessing() ? "on" : "off")}, can process {CanProcess()}, mode {ProcessMode}, catch {CatchBusy}, state {_state}";
        if (!_stallTold) { _stallTold = true; GD.PushWarning($"[ENEMY] {Def.N} (level {Level}) had not thought for {ThinkAge} physics ticks ({why}){(CatchBusy ? ": released from a lost Soul Cube" : "")}"); }
        // its cube was freed mid-catch (a hop, a zone change, the root cleared): let it go. Other stops (dev tools freezing foes for a
        // picture, a fade-out) are on purpose and only logged
        if (CatchBusy) { CatchBusy = false; Visible = true; CollisionLayer = 2; SetPhysicsProcess(true); }
    }

    void AnimLod(bool on, float dt, Camera3D? cam, ulong f)
    {
        StallWatch(dt);
        if (_alBody != _body || _mdlAp != null && _alAp != _mdlAp || _alAp != null && !IsInstanceValid(_alAp)) AlResolve();
        if (!on || AlExempt || cam == null)
        {
            if (_alManual) AlRestore();
            if (_cm != null && _cm.LodEvery != 1) _cm.LodEvery = 1;
            _alEvery = 1; _alFarSkip = false; return;
        }
        if (f >= _alChk)
        {
            int chk = Mathf.Max(1, (int)PerfCfg.F("monsterLod.checkEvery", 4f));
            _alChk = f + (ulong)chk + (_alChk == 0 ? GetInstanceId() % (ulong)chk : 0);
            _alEvery = AlTier(cam);
        }
        if (_cm != null)
        {
            int ce = _alEvery < 0 || _alFarSkip ? 0 : _alEvery;
            if (_cm.LodEvery != ce) _cm.LodEvery = ce;
        }
        var ap = _alAp; if (ap == null || !IsInstanceValid(ap)) return;
        if (!_alManual)
        {
            ap.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
            if (_alSk != null && IsInstanceValid(_alSk)) _alSk.ModifierCallbackModeProcess = Skeleton3D.ModifierCallbackModeProcessEnum.Manual;
            _alManual = true; _alAcc = 0; _alN = 0;
        }
        if (_alEvery < 0 || !ap.Active) { _alAcc = 0; _alN = 0; return; }   // asleep or hidden: nothing to pose (it was paused before too)
        _alAcc = Mathf.Min(_alAcc + dt, 10f);   // out of the picture the clip time is kept and caught up on return
        if (_alEvery == 0 || ++_alN < _alEvery) return;
        float t = _alAcc; _alAcc = 0; _alN = 0;
        ap.Advance(t);
        if (_alSk != null && IsInstanceValid(_alSk)) _alSk.Advance(t);
    }

    /// <summary>The body's mixer and skeleton (a .glb model's, or a character-model foe's), found again when the body changes.</summary>
    void AlResolve()
    {
        _alBody = _body; _alAp = null; _alSk = null; _alManual = false; _alAcc = 0; _alN = 0; _glAcc = 0; _glN = 0; _alFarSkip = false;
        if (_mdlAp != null && IsInstanceValid(_mdlAp)) { _alAp = _mdlAp; _alSk = _mdl?.FindChild("Skeleton3D", true, false) as Skeleton3D; }
        else if (_av != null && IsInstanceValid(_av) && _av.Body != null && IsInstanceValid(_av.Body)) { _alAp = _av.Body.GetNodeOrNull<AnimationPlayer>("Anim"); _alSk = _av.Skel; }
        // a kept body (EnemyPool.cs) may still be in manual mode from its last owner
        if (_alAp != null) _alManual = _alAp.CallbackModeProcess == AnimationMixer.AnimationCallbackModeProcess.Manual;
    }

    /// <summary>Back to the engine's own per-frame processing (knob off, a dev check, an exempt body).</summary>
    void AlRestore()
    {
        _alManual = false;
        if (_alAp != null && IsInstanceValid(_alAp))
        {
            if (_alAcc > 0 && _alAp.Active) _alAp.Advance(_alAcc);
            _alAp.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Idle;
        }
        if (_alSk != null && IsInstanceValid(_alSk)) _alSk.ModifierCallbackModeProcess = Skeleton3D.ModifierCallbackModeProcessEnum.Idle;
        _alAcc = 0; _alN = 0;
    }

    /// <summary>The update rate from the camera: distance scaled by the body's height, and whether it is anywhere near the picture.</summary>
    int AlTier(Camera3D cam)
    {
        if (!Visible || _body == null || !IsInstanceValid(_body) || !_body.Visible) return -1;
        var p = GlobalPosition; float d = cam.GlobalPosition.DistanceTo(p);
        float h = _cm != null && IsInstanceValid(_cm) ? Mathf.Max(.1f, _cm.Height) : Mathf.Max(.1f, HeightM());
        _alFarSkip = _cm != null && IsInstanceValid(_cm) && _cm.FarAt > 0 && d > _cm.FarAt + PerfCfg.F("monsterLod.farMeshFade", 6f);
        // a blow under way is posed every frame: the strike's hitbox follows the blade, the jaws or the head bone (EnemyStrike.cs)
        if (_state is State.Wind or State.Strike or State.Recover or State.Breath) { _alFarSkip = false; return 1; }
        // a hunter near the camera is posed every frame, in the picture or not (it may step into view, or strike, at any moment)
        if (Hunting && d < PerfCfg.F("monsterLod.huntNear", 20f)) { _alFarSkip = false; return 1; }
        int far = Mathf.Max(1, (int)PerfCfg.F("monsterLod.farEvery", 4f));
        if (d > 4f && PerfCfg.On("monsterLod.offScreen", true))
        {
            float m = PerfCfg.F("enemies.viewMargin", 1.35f);
            if (!Targeting.OnScreen(cam, p, out _, m) && !Targeting.OnScreen(cam, p + Vector3.Up * h * .5f, out _, m) && !Targeting.OnScreen(cam, p + Vector3.Up * h, out _, m))
                return Hunting ? far : 0;   // (a hunter out of the picture keeps a slow pose: it may be about to strike)
        }
        float k = Mathf.Clamp(PerfCfg.F("monsterLod.sizeRef", 1.8f) / h, PerfCfg.F("monsterLod.sizeMin", .4f), PerfCfg.F("monsterLod.sizeMax", 1.5f)), de = d * k;
        if (de < PerfCfg.F("monsterLod.near", 20f)) return 1;
        if (de < PerfCfg.F("monsterLod.mid", 45f)) return Mathf.Max(1, (int)PerfCfg.F("monsterLod.midEvery", 2f));
        return far;
    }

    /// <summary>The gait layer (bob, lean, sway on the model root) at the body's pose rate (AnimateModel calls this every tick).</summary>
    void GaitLayerLod(float dt)
    {
        if (!_alManual || _alEvery == 1)
        {
            if (_glAcc > 0) { dt += _glAcc; _glAcc = 0; _glN = 0; }
            GaitLayer(dt); return;
        }
        _glAcc = Mathf.Min(_glAcc + dt, .5f);
        if (_alEvery <= 0 || ++_glN < _alEvery) return;
        float t = _glAcc; _glAcc = 0; _glN = 0; GaitLayer(t);
    }

    /// <summary>BuildCreature: the far version of a procedural animal (monsterLod.farMesh), before its slots are read.</summary>
    void CreatureFar(CreatureModel c)
    {
        if (PetBody || AlExempt || Def.Fly || !MonsterLodOn || !PerfCfg.On("monsterLod.farMesh", true)) return;
        float at = PerfCfg.F("monsterLod.farMeshAt", 35f); if (at <= 0) return;
        at *= Mathf.Max(1f, c.Height / Mathf.Max(.1f, PerfCfg.F("monsterLod.sizeRef", 1.8f)));   // a big body keeps its detail farther
        c.AddFar(at, PerfCfg.F("monsterLod.farMeshFade", 6f));
    }

    /// <summary>A small body (scale or height under monsterLod.smallScale) casts no shadow past monsterLod.smallShadow metres.</summary>
    bool SmallNoShadow(float d2)
    {
        if (!MonsterLodOn) return false;
        float near = PerfCfg.F("monsterLod.smallShadow", 20f), sm = PerfCfg.F("monsterLod.smallScale", .6f);
        if (near <= 0 || d2 <= near * near) return false;
        float h = _cm != null && IsInstanceValid(_cm) ? _cm.Height : HeightM();
        return _scale < sm || h < sm;
    }
}
