using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// A corgi (2026-12-06, data/corgi.json, model tools/kaykit/kk_corgi.py): wild (wanders, sniffs, sits, naps; tamed by affection: Pet,
/// Feed a bone, then "Ask to be your companion") or the hero's one companion (follows, never fights, picks up drops and gold, digs up
/// small finds; pet and feed it for happiness). Not an Enemy and in no monster group, so monsters never target it, their areas never
/// reach it and Soul Cubes cannot catch it. The hero's own blows, shots and areas DO reach it (CorgiWorld.Harm: a warning, then the
/// devour cutscene). The body is CreatureModel "corgi", ticked here with this node's poses layered on its pivots (sit, lie, sleep, sniff,
/// dig, eat, bark, the happy hop, the wag, and the cutscene's grow / lunge / shake / chomp).
/// </summary>
public partial class Corgi : CharacterBody3D, IInteractable
{
    public static readonly List<Corgi> All = new();
    public bool Owned; public float Affection; public bool Cut; public float HarmCd;
    public bool Hittable => !Cut && Visible && IsInsideTree() && !CorgiCutscene.Active;
    public Hitbox.Body Body => new(GlobalPosition, .62f * CutGrow, .32f);
    /// <summary>The cutscene's controls (CorgiCutscene.cs): size, lunge, jaw, head shake, neck, sit.</summary>
    public float CutGrow = 1, CutLunge, CutJaw, CutShake, CutNeck, CutSit;

    CreatureModel? _m; Node3D _vis = null!; Label3D _bubble = null!; Node3D _bar = null!; MeshInstance3D _fill = null!; Rig _rig = null!;
    float _gravity, _yaw, _think, _petCd, _boneCd, _bubbleT, _barT, _stateT, _digT = 60, _idleT, _t, _chowT, _flinchT, _zzzT;
    float _eatT, _barkT, _happyT, _wSit, _wLie, _wSniff, _wDig, _wEat, _wBark, _wHappy, _wag;
    enum State { Wander, Sniff, Sit, Lie, Sleep, Approach, Follow, Loot, Dig }
    State _st = State.Sit; Vector3 _goal, _home; float _speed; Loot? _loot; readonly HashSet<ulong> _skipLoot = new(); StepEase _stepE;

    // ---------------------------------------------------------------- the pivots of the body (shared with the shrine's statue)
    public sealed class Rig
    {
        public Node3D? Body, Neck, Head, Jaw, T0, T1, EarL, EarR; public readonly Node3D?[] Hip = new Node3D?[4], Knee = new Node3D?[4];
        public readonly Vector3[] HipRest = new Vector3[4]; public Vector3 BodyRest;
        public static Rig Of(Node m)
        {
            Node3D? N(string n) => m.FindChild(n, true, false) as Node3D;
            var r = new Rig { Body = N("body"), Neck = N("neck"), Head = N("head"), Jaw = N("jaw"), T0 = N("tail0"), T1 = N("tail1"), EarL = N("earL"), EarR = N("earR") };
            string[] legs = { "FL", "FR", "HL", "HR" };
            for (int i = 0; i < 4; i++) { r.Hip[i] = N("hip" + legs[i]); r.Knee[i] = N("knee" + legs[i]); if (r.Hip[i] != null) r.HipRest[i] = r.Hip[i]!.Position; }
            if (r.Body != null) r.BodyRest = r.Body.Position;
            return r;
        }
    }
    /// <summary>The shrine's golden statue: sitting up, ears high, tail out.</summary>
    public static void PoseStatue(CreatureModel m) { var r = Rig.Of(m); Pose(r, 1f, 0, 0, 0, 0, 0, 0, 0, 0, 0); }

    // ---------------------------------------------------------------- set up
    public override void _Ready()
    {
        All.Add(this); AddToGroup("interact"); CollisionLayer = 0; CollisionMask = 1;
        PhysicsInterpolationMode = PhysicsInterpolationModeEnum.On;
        _gravity = (float)ProjectSettings.GetSetting("physics/3d/default_gravity");
        AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = .22f, Height = .56f }, Position = new Vector3(0, .3f, 0) });
        _vis = new Node3D { Name = "Vis" }; AddChild(_vis);
        float h = CorgiWorld.Height;
        _m = CreatureModel.Make("corgi", h);
        if (_m != null) { _vis.AddChild(_m); _m.SetProcess(false); _rig = Rig.Of(_m); } else _rig = new Rig();
        _bubble = new Label3D { FontSize = 34, OutlineSize = 10, PixelSize = .005f, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = true, Modulate = new Color(1f, .97f, .92f),
            OutlineModulate = new Color(.22f, .08f, .16f, .95f), Position = new Vector3(0, h + .55f, 0), Visible = false, Width = 520, AutowrapMode = TextServer.AutowrapMode.WordSmart, RenderPriority = 3, OutlineRenderPriority = 2 };
        AddChild(_bubble);
        _bar = new Node3D { Position = new Vector3(0, h + .28f, 0), Visible = false }; AddChild(_bar);
        _bar.AddChild(new MeshInstance3D { Mesh = BarMesh, MaterialOverride = Mat(new Color(.08f, .05f, .08f, .85f), 0), Scale = new Vector3(.56f, .07f, 1), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        _fill = new MeshInstance3D { Mesh = BarMesh, MaterialOverride = Mat(new Color(1f, .45f, .62f), 1), Position = new Vector3(0, 0, .002f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }; _bar.AddChild(_fill);
        var heart = MakeHeart(Mat(new Color(1f, .3f, .5f), 2)); heart.Position = new Vector3(-.36f, 0, .004f); heart.Scale = Vector3.One * .9f; _bar.AddChild(heart);
        _yaw = GD.Randf() * Mathf.Tau; Rotation = new Vector3(0, _yaw, 0); _home = GlobalPosition;
        _digT = DigEvery();
        if (Owned) _st = State.Follow;
    }
    public override void _ExitTree() { All.Remove(this); if (CorgiWorld.Pal == this) CorgiWorld.Pal = null; }

    static QuadMesh? _barMesh; static QuadMesh BarMesh => _barMesh ??= new QuadMesh { Size = Vector2.One };
    static readonly Dictionary<int, StandardMaterial3D> _mats = new();
    static StandardMaterial3D Mat(Color c, int prio)
    {
        int k = c.ToRgba32().GetHashCode() * 7 + prio;
        if (_mats.TryGetValue(k, out var m)) return m;
        return _mats[k] = new StandardMaterial3D { AlbedoColor = c, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, NoDepthTest = true, RenderPriority = 4 + prio,
            Transparency = c.A < 1 ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
    }
    static SphereMesh? _hs; static BoxMesh? _hb;
    /// <summary>A little heart: two balls and a turned square (facing +Z).</summary>
    static Node3D MakeHeart(Material m)
    {
        _hs ??= new SphereMesh { Radius = .05f, Height = .1f, RadialSegments = 10, Rings = 6 }; _hb ??= new BoxMesh { Size = new Vector3(.07f, .07f, .02f) };
        var h = new Node3D();
        h.AddChild(new MeshInstance3D { Mesh = _hs, MaterialOverride = m, Position = new Vector3(-.03f, .02f, 0), Scale = new Vector3(1, 1, .3f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        h.AddChild(new MeshInstance3D { Mesh = _hs, MaterialOverride = m, Position = new Vector3(.03f, .02f, 0), Scale = new Vector3(1, 1, .3f), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        h.AddChild(new MeshInstance3D { Mesh = _hb, MaterialOverride = m, Position = new Vector3(0, -.02f, 0), Rotation = new Vector3(0, 0, Mathf.Pi / 4), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        return h;
    }
    /// <summary>Hearts float up from it (petting, feeding, taming).</summary>
    public void Hearts(int n)
    {
        var cam = GetViewport()?.GetCamera3D(); float h = CorgiWorld.Height * CutGrow;
        for (int i = 0; i < n; i++)
        {
            var hn = MakeHeart(Mat(new Color(1f, .35f, .55f), 2)); GetParent().AddChild(hn);
            var at = GlobalPosition + new Vector3((float)GD.RandRange(-.3, .3), h + .1f, (float)GD.RandRange(-.3, .3)); hn.GlobalPosition = at;
            if (cam != null) hn.LookAt(2 * at - cam.GlobalPosition, Vector3.Up);
            hn.Scale = Vector3.One * .01f;
            var tw = hn.CreateTween(); tw.SetParallel();
            tw.TweenProperty(hn, "scale", Vector3.One * (1.2f + GD.Randf() * .6f), .25f).SetDelay(i * .12f);
            tw.TweenProperty(hn, "global_position", at + Vector3.Up * (.9f + GD.Randf() * .4f), 1.3f).SetDelay(i * .12f).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Sine);
            tw.Chain().TweenProperty(hn, "scale", Vector3.One * .01f, .25f); tw.Chain().TweenCallback(Callable.From(hn.QueueFree));
        }
    }
    public void Say(string text, float secs) { if (text == "" || _bubble == null) return; _bubble.Text = text; _bubble.Visible = true; _bubbleT = secs; }
    public void Cheer() { _happyT = 2.2f; _barkT = .5f; Hearts(5); Sfx.Play("wand_zap", .3f, .55f); }
    public void Flinch() { _flinchT = .3f; _barkT = .4f; Sfx.Play("hurt", .45f, 2.1f); }
    public void GoWild()
    {
        Owned = false; Name = "CorgiWild"; Affection = 0; _home = GlobalPosition; _st = State.Sit; _stateT = 3f; _loot = null; Visible = true;
        if (CorgiWorld.Pal == this) CorgiWorld.Pal = null;
    }
    public void Teleport(Vector3 at) { GlobalPosition = at; Velocity = Vector3.Zero; ResetPhysicsInterpolation(); _home = at; }
    public void FaceYaw(float yaw) { _yaw = yaw; Rotation = new Vector3(0, yaw, 0); }
    public float Yaw => _yaw;
    /// <summary>The jaws in world space (the cutscene holds the hero there).</summary>
    public Vector3 BiteAt { get { if (_m != null && _m.BitePoint(out var at, out _)) return at; return GlobalPosition + Vector3.Up * CorgiWorld.Height * .6f * CutGrow; } }

    // ---------------------------------------------------------------- interact: pet, feed, ask
    static float A(string k, float d) => CorgiWorld.F("affection", k, d);
    static int Bones => Game.D.Mats.GetValueOrDefault("bone");
    bool AskReady => !Owned && Affection >= A("ask", 100);
    string _prompt = ""; int _promptKey = int.MinValue;
    public string Prompt
    {
        get
        {
            int key = (Owned ? 1 : 0) | (AskReady ? 2 : 0) | (_petCd > 0 ? 4 : 0) | (_boneCd > 0 ? 8 : 0) | (CorgiWorld.Save.Owned ? 16 : 0) | (Mathf.FloorToInt(Affection) << 6) | (Mathf.Min(Bones, 999) << 16);
            if (key == _promptKey) return _prompt; _promptKey = key;
            string nm = Owned ? CorgiWorld.Save.Name : "the corgi";
            string bone = Bones > 0 ? $"Feed {nm} a bone ({Bones} left)" : "";
            if (AskReady && !CorgiWorld.Save.Owned) _prompt = "Ask to be your companion";
            else if (_petCd <= 0) _prompt = $"Pet {nm}" + (Owned ? "" : $"  ({Affection:0}/{A("ask", 100):0} affection)") + (AskReady ? "  (you already have a companion)" : "");
            else if (bone != "" && _boneCd <= 0) _prompt = bone;
            else _prompt = Owned ? $"{nm} is wiggling happily" : "The corgi is still wiggling";
            return _prompt;
        }
    }
    public bool CanInteract => !Cut && !CorgiCutscene.Active && Visible;
    public void Interact()
    {
        if (Player.Instance is not { Dead: false } p) return;
        _barT = 5f; var s = CorgiWorld.Save; float mul = Owned ? 1f : CorgiWorld.GainMul;
        if (AskReady && !s.Owned) { CorgiWorld.Tame(this); return; }
        FaceYaw(Util.YawTo(p.GlobalPosition.X - GlobalPosition.X, p.GlobalPosition.Z - GlobalPosition.Z));
        if (_petCd <= 0)
        {
            _petCd = A("petCd", 6);
            if (Owned) s.Happy = Mathf.Min(100, s.Happy + CorgiWorld.F("owned", "happyPet", 8));
            else Affection = Mathf.Min(A("max", 100), Affection + A("pet", 9) * mul);
            _happyT = 1.6f; Hearts(mul < 1 ? 1 : 3); Say(CorgiWorld.Line("pet"), 2.2f); Sfx.Play("pickup", .6f, 1.3f);
            if (mul < 1 && GD.Randf() < .5f) Say(CorgiWorld.Line("chow"), 2.5f);
            if (_st is State.Lie or State.Sleep) { _st = State.Sit; _stateT = 4f; }
        }
        else if (Bones > 0 && _boneCd <= 0)
        {
            _boneCd = A("boneCd", 2); Game.D.Mats["bone"] = Bones - 1;
            if (Owned) s.Happy = Mathf.Min(100, s.Happy + CorgiWorld.F("owned", "happyBone", 20));
            else Affection = Mathf.Min(A("max", 100), Affection + A("bone", 24) * mul);
            _eatT = 1.8f; Hearts(mul < 1 ? 1 : 4); Say(CorgiWorld.Line("bone"), 2.2f); Sfx.Play("blunt_hit", .35f, 1.6f); Game.Notify();
        }
        else { _barkT = .35f; Sfx.Play("wand_zap", .25f, .6f); }
        if (AskReady && !s.Owned) { Say(CorgiWorld.Line("ask"), 3f); Ui.Note("The corgi adores you. Interact again: ask it to be your companion", new Color(1f, .75f, .85f)); }
        Game.Notify();
    }

    // ---------------------------------------------------------------- behaviour
    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta; var p = Player.Instance;
        if (p == null || !IsInstanceValid(p)) { if (!Owned) QueueFree(); return; }
        _petCd -= dt; _boneCd -= dt; _flinchT -= dt; _eatT -= dt; _barkT -= dt; _happyT -= dt; _chowT -= dt;
        if (Cut) { Velocity = Vector3.Zero; return; }   // the cutscene places and poses it
        if (Owned && p.CorgiForm) { if (Visible) Visible = false; GlobalPosition = p.GlobalPosition; return; }   // the hero wears its shape
        if (!Visible) { Visible = true; Teleport(Behind(p)); }
        var me = GlobalPosition; var hero = p.GlobalPosition; float dHero = new Vector2(hero.X - me.X, hero.Z - me.Z).Length();
        if (Owned && (dHero > CorgiWorld.F("owned", "teleport", 40) || me.Y < hero.Y - 20 || (me.Y > hero.Y + 20 && p.IsOnFloor()))) { var to = Behind(p); Teleport(BlockWorld.Open(to, .8f) ? to : hero + Vector3.Up * .3f); return; }
        if (!Owned && dHero > A("awayDist", 25)) Affection = Mathf.Max(0, Affection - A("decayPerMin", 6) / 60f * dt);
        _think -= dt; _stateT -= dt;
        if (_think <= 0) { _think = Owned ? .25f : .5f; if (Owned) ThinkOwned(p, dHero); else ThinkWild(p, dHero); }
        if (_st == State.Dig) DigTick(p, dt);
        if (_st == State.Loot && _loot != null && IsInstanceValid(_loot) && !_loot.IsQueuedForDeletion())
        {
            var to = _loot.GlobalPosition - me; to.Y = 0;
            if (to.Length() < 1.0f) { _loot.PetPickup(p); _skipLoot.Add(_loot.GetInstanceId()); _loot = null; _st = State.Follow; _happyT = .8f; }
            else _goal = _loot.GlobalPosition;
        }
        if (_st == State.Follow) FollowGoal(p, dHero);
        if (_st == State.Sleep && (_zzzT -= dt) <= 0) { _zzzT = 3.2f; Say("z z z", 2f); }

        // move
        var v = Velocity; if (!IsOnFloor()) v.Y -= _gravity * dt; else v.Y = -.5f;
        var dir = _goal - me; dir.Y = 0; bool moving = _speed > 0 && dir.Length() > .3f;
        if (moving) { dir = dir.Normalized(); v.X = dir.X * _speed; v.Z = dir.Z * _speed; _yaw = Mathf.LerpAngle(_yaw, Util.YawTo(dir.X, dir.Z), 1f - Mathf.Exp(-9f * dt)); }
        else
        {
            v.X = Mathf.MoveToward(v.X, 0, 20 * dt); v.Z = Mathf.MoveToward(v.Z, 0, 20 * dt);
            if (_st is State.Approach or State.Sit && dHero < 8f) _yaw = Mathf.LerpAngle(_yaw, Util.YawTo(hero.X - me.X, hero.Z - me.Z), 1f - Mathf.Exp(-4f * dt));   // it watches you
        }
        FloorSnapLength = BlockStep.DownMax;
        float stepUp = moving && BlockWorld.Enabled ? BlockStep.StepUp(this, v, .4f, 1.1f) : 0; if (stepUp > 0) _stepE.Add(stepUp);
        if (stepUp <= 0 && IsOnWall() && IsOnFloor() && moving) v.Y = 5.5f;
        float y0 = GlobalPosition.Y; bool f0 = IsOnFloor();
        Velocity = v; MoveAndSlide();
        if (f0 && IsOnFloor() && y0 - GlobalPosition.Y is var drop && drop > .2f && drop <= BlockStep.DownMax + .05f) _stepE.Add(-drop);
        else if (BlockWorld.Enabled) BlockStep.StickDown(this, f0);
        Rotation = new Vector3(0, _yaw, 0);
        if (_flinchT > 0) { var away = me - hero; away.Y = 0; if (away.LengthSquared() > .01f) Velocity += away.Normalized() * 2f * dt * 10f; }
    }

    Vector3 Behind(Player p) { var f = p.Facing(); var side = f.Cross(Vector3.Up); var at = p.GlobalPosition - f * 2.2f + side * 1.3f; return new Vector3(at.X, p.GlobalPosition.Y + .3f, at.Z); }

    void ThinkWild(Player p, float dHero)
    {
        var me = GlobalPosition; var hero = p.GlobalPosition;
        if (CorgiWorld.Chow && dHero < 4f && _chowT <= 0) { _chowT = 14f; Say(CorgiWorld.Line("chow"), 2.5f); }
        bool curious = !p.Dead && dHero < 12f && dHero > 1.9f && (Affection >= 30 || Bones > 0) && !CorgiWorld.Chow;
        if (curious && _st is not (State.Sleep or State.Approach)) { _st = State.Approach; _stateT = 6f; }
        if (_st == State.Approach)
        {
            if (!curious || _stateT <= 0) { _st = State.Sit; _stateT = 4f; }
            else { _goal = hero; _speed = dHero > 2.4f ? Sp("trot", 3.2f) : 0; return; }
        }
        if (_stateT > 0 && !(_st == State.Wander && new Vector2(_goal.X - me.X, _goal.Z - me.Z).Length() < .4f)) { if (_st != State.Wander) _speed = 0; return; }
        float r = GD.Randf();
        if (r < .5f)
        {
            _st = State.Wander; _stateT = 8f;
            for (int k = 0; k < 4; k++)
            {
                float a = GD.Randf() * Mathf.Tau, d = 2f + GD.Randf() * 6f; var g = _home + new Vector3(Mathf.Cos(a) * d, 0, Mathf.Sin(a) * d);
                if (BlockWorld.FluidAt(new Vector3(g.X, me.Y, g.Z)) == "water") continue;
                _goal = g; break;
            }
            _speed = GD.Randf() < .25f ? Sp("trot", 3.2f) : Sp("walk", 1.4f);
        }
        else if (r < .7f) { _st = State.Sniff; _stateT = 2f + GD.Randf() * 2.5f; _speed = 0; }
        else if (r < .88f) { _st = State.Sit; _stateT = 3f + GD.Randf() * 4f; _speed = 0; }
        else if (r < .95f) { _st = State.Lie; _stateT = 5f + GD.Randf() * 5f; _speed = 0; }
        else { _st = State.Sleep; _stateT = 10f + GD.Randf() * 10f; _speed = 0; _zzzT = 1f; }
    }
    static float Sp(string k, float d) => CorgiWorld.F("speed", k, d);

    void ThinkOwned(Player p, float dHero)
    {
        var hero = p.GlobalPosition;
        float heroSpeed = new Vector2(p.Velocity.X, p.Velocity.Z).Length();
        _idleT = heroSpeed < .2f ? _idleT + .25f : 0;
        if (_st == State.Dig) return;
        // loot: the nearest drop or gold near its owner
        if (_loot == null || !IsInstanceValid(_loot) || _loot.IsQueuedForDeletion())
        {
            _loot = null; float best = CorgiWorld.F("owned", "lootRange", 14);
            foreach (var n in GetTree().GetNodesInGroup("loot"))
            {
                if (n is not Loot l || l.Hold || l.IsQueuedForDeletion() || _skipLoot.Contains(l.GetInstanceId())) continue;
                float d = l.GlobalPosition.DistanceTo(hero); if (d < best) { best = d; _loot = l; }
            }
        }
        if (_loot != null) { _st = State.Loot; _speed = Mathf.Max(Sp("run", 6.5f), heroSpeed * 1.1f); return; }
        // a little dig now and then, near its owner, on open ground
        _digT -= .25f;
        if (_digT <= 0 && dHero < 10f && IsOnFloor() && !Dungeon.Active && !p.Dead)
        {
            _digT = DigEvery(); _st = State.Dig; _stateT = 2.4f; _speed = 0; Say(CorgiWorld.Line("dig"), 2f); return;
        }
        if (_idleT > 25f && dHero < 6f) { if (_st != State.Sleep) { _st = State.Sleep; _zzzT = 1f; } _speed = 0; return; }
        if (_idleT > 7f && dHero < 6f) { if (_st != State.Sit && _st != State.Sleep) _st = State.Sit; _speed = 0; return; }
        _st = State.Follow;
    }
    static float DigEvery() { var (lo, hi) = CorgiWorld.Range("owned", "digEvery", 70, 160); return (float)GD.RandRange(lo, hi); }

    void FollowGoal(Player p, float dHero)
    {
        float lmin = CorgiWorld.F("owned", "leashMin", 2.5f), lmax = CorgiWorld.F("owned", "leashMax", 6f);
        var spot = Behind(p); float heroSpeed = new Vector2(p.Velocity.X, p.Velocity.Z).Length();
        _goal = spot;
        if (dHero > lmax) _speed = Mathf.Max(Sp("run", 6.5f), heroSpeed * 1.15f);
        else if (dHero > lmin || (spot - GlobalPosition).Length() > 2.2f) _speed = Mathf.Max(Sp("trot", 3.2f), heroSpeed);
        else _speed = 0;
    }

    float _dustT;
    void DigTick(Player p, float dt)
    {
        _dustT -= dt; if (_dustT <= 0) { _dustT = .18f; Fx.Burst(GlobalPosition - GlobalTransform.Basis.Z * .3f + Vector3.Up * .05f, new Color(.55f, .42f, .3f), 4, 2f, .45f, .06f, -9f, "dirt"); }
        if (_stateT > 0) return;
        _st = State.Follow; _happyT = 1.2f;
        if (!CorgiWorld.RollFind(out string mat, out int n, out int gold)) return;
        if (gold > 0) { Loot.Drop(GlobalPosition + Vector3.Up * .3f, gold); Say($"*found {gold} gold!*", 2.2f); }
        else if (mat != "" && n > 0)
        {
            var d = Game.D; d.Mats[mat] = d.Mats.GetValueOrDefault(mat) + n; var md = GatherDb.Mat(mat);
            Ui.Note($"{CorgiWorld.Save.Name} dug up {n} {md.Name}", md.Col.Lightened(.2f)); Say($"*found {md.Name}!*", 2.2f); Game.Notify();
        }
        Sfx.Play("pickup", .5f, 1.4f); Hearts(1);
    }

    // ---------------------------------------------------------------- drawing: the gait, then the poses on top
    public override void _Process(double delta)
    {
        float dt = Mathf.Min((float)delta, .1f); _t += dt;
        if (_bubbleT > 0) { _bubbleT -= dt; if (_bubbleT <= 0) _bubble.Visible = false; }
        if (!Visible || _m == null) return;
        _m.Speed = new Vector2(Velocity.X, Velocity.Z).Length() / Mathf.Max(.3f, CutGrow);
        _m.Flash = _flinchT > .15f; _m.Menace = Cut && CutJaw > .05f;
        _m.Tick(dt);
        float k = 1f - Mathf.Exp(-6f * dt);
        bool resting = _speed <= 0 || Velocity.LengthSquared() < .04f;
        _wSit = Mathf.Lerp(_wSit, Mathf.Max(CutSit, _st is State.Sit or State.Approach && resting && !Cut ? 1 : 0), k);
        _wLie = Mathf.Lerp(_wLie, (_st is State.Lie or State.Sleep) && resting && !Cut ? 1 : 0, k * .6f);
        _wSniff = Mathf.Lerp(_wSniff, _st == State.Sniff && !Cut ? 1 : 0, k);
        _wDig = Mathf.Lerp(_wDig, _st == State.Dig && !Cut ? 1 : 0, k * 1.5f);
        _wEat = Mathf.Lerp(_wEat, _eatT > 0 ? 1 : 0, k * 1.5f);
        _wBark = Mathf.Lerp(_wBark, _barkT > 0 ? 1 : 0, 1f - Mathf.Exp(-18f * dt));
        _wHappy = Mathf.Lerp(_wHappy, _happyT > 0 ? 1 : 0, k);
        float wagWant = Cut ? .2f : _happyT > 0 || _eatT > 0 || _st == State.Approach ? 1f : Owned && _st != State.Sleep ? .55f : _st == State.Sleep ? 0f : .25f;
        _wag = Mathf.Lerp(_wag, wagWant, k);
        Pose(_rig, _wSit, _wLie, _st == State.Sleep ? _wLie : 0, _wSniff, _wDig, _wEat, _wBark, _wHappy, _wag, _t);
        // the cutscene's controls on top
        if (Cut)
        {
            if (_rig.Neck != null) _rig.Neck.Rotation += new Vector3(CutNeck, 0, 0);
            if (_rig.Head != null) _rig.Head.Rotation += new Vector3(0, CutShake, CutShake * .3f);
            if (_rig.Jaw != null) _rig.Jaw.Rotation += new Vector3(-CutJaw, 0, 0);
            if (_rig.Body != null) _rig.Body.Position += new Vector3(0, 0, -CutLunge * .12f);
        }
        float hop = Mathf.Abs(Mathf.Sin(_t * 9f)) * .07f * _wHappy * (Cut ? 0 : 1);
        _vis.Position = new Vector3(0, hop - _stepE.Tick(dt), 0);
        float g = Mathf.Max(.05f, CutGrow); if (!Mathf.IsEqualApprox(_vis.Scale.X, g)) _vis.Scale = Vector3.One * g;
        // the affection / happiness bar: near the hero or just after an interaction
        var p = Player.Instance; _barT -= dt;
        bool showBar = !Cut && p != null && (_barT > 0 || (!Owned && Affection > 0 && p.GlobalPosition.DistanceSquaredTo(GlobalPosition) < 64f));
        if (_bar.Visible != showBar) _bar.Visible = showBar;
        if (showBar)
        {
            float f = Owned ? CorgiWorld.Save.Happy / 100f : Affection / Mathf.Max(1, A("ask", 100));
            f = Mathf.Clamp(f, .001f, 1f); const float W = .52f;
            _fill.Scale = new Vector3(W * f, .05f, 1); _fill.Position = new Vector3(-W / 2 + W * f / 2, 0, .002f);
            if (GetViewport()?.GetCamera3D() is { } cam) { var at = _bar.GlobalPosition; var away = 2 * at - cam.GlobalPosition; if ((away - at).LengthSquared() > .001f) _bar.LookAt(away, Vector3.Up); }
            _bar.Position = new Vector3(0, CorgiWorld.Height + .28f + hop, 0);
        }
    }

    /// <summary>
    /// The poses on the model's pivots after its own step (which set their rotations this frame, so these add on): sit (body up at the
    /// front, hind legs folded under), lie / sleep (low, legs out, head down), sniff (nose to the ground, a twitch), dig (front paws
    /// paddling), eat (head down, chomping), bark (head up, mouth open), happy (a butt wiggle) and the tail wag.
    /// </summary>
    static void Pose(Rig r, float sit, float lie, float sleep, float sniff, float dig, float eat, float bark, float happy, float wag, float t)
    {
        if (r.Body != null)
        {
            r.Body.Rotation += new Vector3(.5f * sit - .22f * dig - .08f * eat, Mathf.Sin(t * 22f) * .07f * wag * (1 - lie), Mathf.Sin(t * 11f) * .08f * happy);
            r.Body.Position += new Vector3(0, -.035f * sit - .1f * lie, .03f * sit);
        }
        for (int i = 0; i < 4; i++)
        {
            var h = r.Hip[i]; var kn = r.Knee[i]; if (h == null) continue; bool hind = i >= 2; float side = (i & 1) == 0 ? -1 : 1;
            float hx = 0, kx = 0;
            if (hind) { hx += 1.15f * sit; kx += -1.6f * sit; } else { hx += -.08f * sit; }
            if (hind) { hx += -1.35f * lie; } else { hx += 1.4f * lie; }
            if (!hind) hx += Mathf.Sin(t * 19f + (side > 0 ? Mathf.Pi : 0)) * .9f * dig + .5f * dig;
            h.Rotation += new Vector3(hx, 0, 0);
            if (kn != null) kn.Rotation += new Vector3(kx, 0, 0);
            h.Position = r.HipRest[i] + new Vector3(0, -.085f * lie - (hind ? .04f * sit : 0), hind ? .02f * sit : 0);
        }
        float neck = -.38f * sit - .5f * lie - .2f * sleep - .75f * sniff - .45f * dig - .7f * eat + .3f * bark;
        if (r.Neck != null) r.Neck.Rotation += new Vector3(neck, 0, 0);
        if (r.Head != null) r.Head.Rotation += new Vector3(Mathf.Sin(t * 15f) * .06f * sniff + .15f * lie, Mathf.Sin(t * 3.1f) * .25f * happy, -.25f * sleep);
        if (r.Jaw != null) r.Jaw.Rotation += new Vector3(-(.25f + .25f * Mathf.Sin(t * 16f)) * eat - .5f * bark - .12f * happy, 0, 0);
        float ear = -.35f * sleep + .12f * bark;
        if (r.EarL != null) r.EarL.Rotation += new Vector3(ear, 0, .15f * sleep);
        if (r.EarR != null) r.EarR.Rotation += new Vector3(ear, 0, -.15f * sleep);
        if (r.T0 != null) r.T0.Rotation += new Vector3(.3f * wag, Mathf.Sin(t * 24f) * .95f * wag, 0);
        if (r.T1 != null) r.T1.Rotation += new Vector3(0, Mathf.Sin(t * 24f - .9f) * .7f * wag, 0);
    }
}
