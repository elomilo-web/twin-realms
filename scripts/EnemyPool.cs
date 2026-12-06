using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Monster bodies reused (data/perf.json "pool"; the owner, 2026-12-05: "implement the reuse monster models"). Making a monster's body
/// (a .glb copy with its own materials, a procedural animal, a gear-dressed character model) was the dearest part of a spawn, and fights
/// and camps spawn and kill all the time. So:
///  - a dead monster whose dissolve ends (and that would be freed) hands its body, reset, to a pool for its look: the key holds every
///    input of the build (type, model file, realm, size, tint, glow), so a reused body looks exactly as a new one would;
///  - a new monster of that look takes a kept body first (BuildShape), with its materials, clip picks and walk speeds as they were;
///  - the builds that remain are spread: at most buildsPerFrame a frame across the game; a spawn past that waits a frame with an empty,
///    hidden, paused body (WaitBody), first come first served.
/// Bosses with their own bodies (duelist, Scarletta, raid bosses, shades), dummies, stand-ins, a host's puppets, pet bodies (and so the
/// MobAnimCheck tool) and World Lab overrides never take part. pool.on false = all of it off (every body built at once, freed at death).
/// </summary>
public partial class Enemy
{
    /// <summary>A kept body and what the Enemy knew about it.</summary>
    sealed class Kept
    {
        public Node3D Body = null!; public TintSlot[] Mats = null!;
        public Node3D? Mdl; public AnimationPlayer? Ap; public CreatureModel? Cm; public Avatar? Av; public EnemyLook? Look;
        public string[] Clips = null!; public bool GFly; public float VWalk, VRun, MdlH, Bob, Lean, Sway; public Vector3 MdlPos;
    }
    static readonly Dictionary<string, Stack<Kept>> _pool = new(); static int _pooled;
    static ulong _buildFrame; static int _builds, _waitN;
    string _poolKey = ""; bool _bodyWait, _waitLbl; ProcessModeEnum _waitPm; SceneTree? _waitTree;

    static bool PoolOn => PerfCfg.On("pool.on", true);
    /// <summary>The look this body is built from ("" = never pooled): only kinds whose build costs (model, animal, character model).</summary>
    string PoolKey()
    {
        if (!PoolOn || PetBody || Puppet || Proxy || IsDummy || Duelist || Scarletta || IsRaid || IsShade || DefOverride != null) return "";
        string kind = Def.Proc != "" ? "c" : Def.Model != "" ? "m" : Def.Kind is "quad" or "dragon" or "wraith" ? "" : Avatar.Available && Avatar.Foe(Type) is { } ? "a" : "";
        if (kind == "") return "";
        string path = Def.Model != "" ? KayKitLook.ChibiMonster(Def.Model) ?? Def.Model : "";
        return $"{kind}|{Type}|{path}|{Def.Proc}|{Realm_()}|{_scale:0.####}|{Def.H:0.####}|{Def.Size:0.####}|{Def.Lift:0.####}|{Def.Tint}|{Def.Emissive}|{Def.Fly}|{Def.Color}";
    }

    /// <summary>One of this frame's model builds (pool.buildsPerFrame, 0 = no cap); force = taken even past the cap.</summary>
    static bool BuildSlot(bool force)
    {
        ulong f = Engine.GetProcessFrames(); if (f != _buildFrame) { _buildFrame = f; _builds = 0; }
        int cap = (int)PerfCfg.F("pool.buildsPerFrame", 3);
        if (!force && cap > 0 && _builds >= cap) return false;
        _builds++; return true;
    }

    /// <summary>
    /// _Ready: true = this spawn waits (the frame's builds are spent, or others wait already) with an empty "Body"; WaitHold hides and
    /// pauses it once _Ready is done, and a later frame builds the real body. A kept body is never waited for (taking one is cheap).
    /// </summary>
    bool WaitBody()
    {
        _poolKey = PoolKey();
        if (_poolKey == "" || _pool.TryGetValue(_poolKey, out var st) && st.Count > 0) return false;
        if (_waitN == 0 && BuildSlot(false)) return false;
        _body = new Node3D { Name = "Body" }; AddChild(_body); _bodyWait = true; _waitN++;
        return true;
    }
    /// <summary>End of _Ready for a waiting spawn: no name over an empty body, no thinking without one, until the build.</summary>
    void WaitHold()
    {
        _waitLbl = _label.Visible; _label.Visible = false; _waitPm = ProcessMode; ProcessMode = ProcessModeEnum.Disabled;
        _waitTree = GetTree(); _waitTree.ProcessFrame += WaitTick;   // (connected in spawn order: the oldest wait builds first)
    }
    void WaitTick()
    {
        if (!IsInstanceValid(this)) return;
        if (!_bodyWait || IsQueuedForDeletion()) { WaitEnd(); return; }
        if (!IsInsideTree() || !BuildSlot(false)) return;   // out of the tree for now, or still past the frame's builds: a later frame
        WaitBuild();
    }
    /// <summary>Freed while waiting (a zone unloaded, a wave cleared): its place in the line is given up, so later spawns are not held.</summary>
    public override void _Notification(int what) { if (what == NotificationPredelete && _bodyWait) WaitEnd(); }
    void WaitEnd()
    {
        if (_waitTree != null && IsInstanceValid(_waitTree)) _waitTree.ProcessFrame -= WaitTick;
        _waitTree = null; if (_bodyWait) { _bodyWait = false; _waitN--; }
    }
    /// <summary>The real body in place of the empty one (its visibility and processing carried over), the name and the brain back on.</summary>
    void WaitBuild()
    {
        var ph = _body; bool vis = ph.Visible; var pm = ph.ProcessMode; RemoveChild(ph); ph.QueueFree();
        WaitEnd(); BuildShape(); _body.Visible = vis; _body.ProcessMode = pm; _tk = (-1, 0, default);
        if (!_label.Visible && _state != State.Dead) _label.Visible = _waitLbl;
        if (ProcessMode == ProcessModeEnum.Disabled) ProcessMode = _waitPm;
    }
    /// <summary>A tool or check asks about the body now (HasModel, ModelPose, Creature, World Lab): build it at once, past the cap.</summary>
    void EnsureBody() { if (_bodyWait && IsInsideTree()) { BuildSlot(true); WaitBuild(); } }

    /// <summary>A kept body of this look, put back as this monster's: false = none kept (build one).</summary>
    bool TakeBody()
    {
        if (!_pool.TryGetValue(_poolKey, out var st)) return false;
        while (st.Count > 0)
        {
            var k = st.Pop(); _pooled--;
            if (!IsInstanceValid(k.Body)) continue;
            _body = k.Body; AddChild(_body);
            _mats.AddRange(k.Mats);
            _mdl = k.Mdl; _mdlAp = k.Ap; _cm = k.Cm; _av = k.Av;
            _aIdle = k.Clips[0]; _aMove = k.Clips[1]; _aWalk = k.Clips[2]; _aAtk = k.Clips[3]; _aHit = k.Clips[4]; _aDie = k.Clips[5]; _aRun = k.Clips[6];
            _gFly = k.GFly; _vWalk = k.VWalk; _vRun = k.VRun; _mdlH = k.MdlH; _gBob = k.Bob; _gLean = k.Lean; _gSway = k.Sway; _mdlPos = k.MdlPos;
            if (k.Look != null && IsInstanceValid(k.Look)) k.Look.E = this;
            if (_mdlAp != null) { _mdlAp.Active = true; _mdlAp.ProcessMode = ProcessModeEnum.Inherit; _mdlAp.SpeedScale = 1; if (_aIdle != "") _mdlAp.Play(_aIdle, 0); _aCur = _aIdle; }
            _av?.Play("idle", 0, 0, true);
            if (_cm != null && Def.Livestock && !PetBody) AddToGroup("livestock");
            _shMeshes = null; _tk = (-1, 0, default);
            return true;
        }
        return false;
    }

    /// <summary>
    /// The dissolve is over and this monster is about to be freed: its body, reset (opaque, untinted, unmoved, shown, processing, shadows
    /// on, idle), goes to the pool for its look; past pool.perType for the look or pool.max in all it is freed with the monster.
    /// </summary>
    void PoolBody()
    {
        if (_poolKey == "" || _bodyWait || Puppet || !PoolOn || _body == null || !IsInstanceValid(_body) || _legs.Count > 0 || _mdl == null && _av == null) return;
        if (!_pool.TryGetValue(_poolKey, out var st)) _pool[_poolKey] = st = new();
        if (st.Count >= (int)PerfCfg.F("pool.perType", 4) || _pooled >= (int)PerfCfg.F("pool.max", 32)) return;
        if (_killT > 0) { _killT = 0; KillFlash(false); }
        if (_shOff && _shMeshes != null) foreach (var g in _shMeshes) if (IsInstanceValid(g)) g.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
        _shOff = false;
        PaintReset();
        _body.Transform = Transform3D.Identity; _body.Visible = true; _body.ProcessMode = ProcessModeEnum.Inherit;
        if (_mdlAp != null && _cm == null && _mdl != null) { _mdl.Position = _mdlPos; _mdl.Rotation = new Vector3(0, Mathf.Pi, 0); }   // (the gait layer's bob and lean)
        if (_cm != null) { _cm.Dead = false; _cm.Flash = false; _cm.Attack = -1; _cm.Breath = false; _cm.Speed = 0; }
        var sk = _mdl != null && _cm == null ? _mdl.FindChild("Skeleton3D", true, false) as Skeleton3D : _av?.Skel;
        var k = new Kept
        {
            Body = _body, Mats = _mats.ToArray(), Mdl = _mdl, Ap = _mdlAp, Cm = _cm, Av = _av, Look = sk?.GetNodeOrNull<EnemyLook>("EnemyLook"),
            Clips = new[] { _aIdle, _aMove, _aWalk, _aAtk, _aHit, _aDie, _aRun }, GFly = _gFly, VWalk = _vWalk, VRun = _vRun, MdlH = _mdlH, Bob = _gBob, Lean = _gLean, Sway = _gSway, MdlPos = _mdlPos,
        };
        RemoveChild(_body); st.Push(k); _pooled++;
        _mats.Clear(); _mdl = null; _mdlAp = null; _cm = null; _av = null; _shMeshes = null;
        _body = new Node3D { Name = "Body" }; AddChild(_body);   // (an empty stand-in till the free: nothing of the kept body is touched again)
    }

    /// <summary>Frees every kept body (World Lab remakes bodies from edited data; the kept ones may be of the old look).</summary>
    static void PoolClear()
    {
        foreach (var st in _pool.Values) foreach (var k in st) if (IsInstanceValid(k.Body)) k.Body.QueueFree();
        _pool.Clear(); _pooled = 0;
    }
    /// <summary>
    /// An area change (MatCache.Settle: loading screens, dungeon / lair in or out, teleports): the kept bodies are of the area left, held
    /// out of the tree with their meshes and materials, so they are freed.
    /// </summary>
    public static void PoolFlush() => PoolClear();
    /// <summary>The kept bodies (out of the tree), for the dev material count.</summary>
    public static IEnumerable<Node> PoolBodies()
    {
        foreach (var st in _pool.Values) foreach (var k in st) if (IsInstanceValid(k.Body)) yield return k.Body;
    }
}
