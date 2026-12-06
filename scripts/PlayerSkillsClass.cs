using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// 2026-12-06 class pass (the owner: "more classes and ensure matching skills and skill tree path ... vampires, werewolves, ninjas,
/// mecha technomancers, summoners, elementalists, boxers, angels, demons"). This file holds the class-only systems; it is
/// self-contained (the captured-mob shapeshift system lives elsewhere, PlayerForm.cs / Shapeshift*):
///  - class resources (data/classes.json res): Blood, Rage, Ki, Heat, Attunement, Momentum, Grace, Corruption, the Summoner's minion count;
///    a bar over the hotbar and a stat bonus that grows in tenths as it fills
///  - transform: a class form (Night Lord, Bloodmoon Form, Mech Pilot, Ascension, Demon Form, Avatar of the Elements):
///    a buff, a look built on the hero, a burst when it starts, an aura / cannon / heal while it lasts
///  - summon: minions that hunt foes and follow the hero (skeletons, wolves, clones, drones, imp, golem, phoenix), capped at 3 + cls_minionCap
///  - stance: the Elementalist's four stances
/// No allocation per frame: the ticks below only walk arrays and reuse lists.
/// </summary>
public partial class Player
{
    /// <summary>Stat keys this file reads (registered in TreeDb.Known; described in TreeDb.StatText).</summary>
    public static readonly string[] ClassKeys = { "cls_resGain", "cls_resP", "cls_resMax", "cls_minionCap", "cls_minionP", "cls_formDur", "cls_formP" };

    // ---------------------------------------------------------------- class resource
    ClassResDef? _res; string _resClass = ""; float _resV, _lastHp = -1; int _resStep = -1; readonly Dictionary<string, float> _resMods = new();
    ClassResBar? _resBar;
    /// <summary>The class resource now (0 with none) and its maximum.</summary>
    public float ResValue => _res == null ? 0 : _res.Minions ? Minion.Live.Count : _resV;
    public float ResMax => _res == null ? 1 : _res.Minions ? MinionCap : Mathf.Max(10, _res.Max + Game.TS["cls_resMax"]);
    public ClassResDef? Res => _res;
    public static int MinionCap => 3 + Mathf.Max(0, Mathf.RoundToInt(Game.TS["cls_minionCap"]));

    void ResInit()
    {
        _resClass = Game.D.Class ?? ""; _res = Classes.Get(_resClass).Res; _resV = _res?.Start ?? 0; _resStep = -1; _lastHp = Hp; _resMods.Clear();
        _stance = -1; for (int i = Buffs.Count - 1; i >= 0; i--) if (IsClassBuff(Buffs[i].id)) Buffs.RemoveAt(i);
        if (_res != null && _resBar == null) { var cl = new CanvasLayer { Layer = 4 }; AddChild(cl); _resBar = new ClassResBar { P = this }; cl.AddChild(_resBar); }
        if (_resBar != null) _resBar.Visible = _res != null;
    }
    bool IsClassBuff(string id) => (_res != null && id == _res.Name) || id is "Fire Stance" or "Frost Stance" or "Storm Stance" or "Earth Stance";

    /// <summary>Add to the class resource (cls_resGain scales gains).</summary>
    public void ResGain(float v)
    {
        if (_res == null || _res.Minions || v == 0) return;
        if (v > 0) v *= Mathf.Max(0, 1 + Game.TS["cls_resGain"] / 100f);
        _resV = Mathf.Clamp(_resV + v, 0, ResMax);
    }

    void ClassTick(float dt)
    {
        if ((Game.D.Class ?? "") != _resClass || _lastHp < 0) ResInit();
        FormTick(dt);
        if (_minionBoostT > 0) _minionBoostT -= dt;
        if (_res == null || Dead) { _lastHp = Hp; return; }
        float max = ResMax;
        if (!_res.Minions)
        {
            // healed or hurt since last frame (a tiny regen tick is ignored)
            float d = Hp - _lastHp, mh = Mathf.Max(1, Game.D.MaxHp()), th = mh * .0015f;
            if (d > th && _res.Heal > 0) ResGain(_res.Heal * d / mh * 100f);
            else if (d < -th && _res.Hurt > 0) ResGain(_res.Hurt * -d / mh * 100f);
            if (_res.Regen > 0) ResGain(_res.Regen * dt);
            if (_res.Decay > 0) _resV = Mathf.Max(0, _resV - _res.Decay * dt);
            if (_res.Vent > 0 && _resV >= max - .01f) Vent();
            if (_res.Drain > 0 && _resV / max > _res.DrainAt) Hp = Mathf.Max(1, Hp - Game.D.MaxHp() * _res.Drain / 100f * dt);
        }
        _lastHp = Hp;
        // the bonus: given in tenths as the bar fills; the dictionary is reused, the stat rebuild runs only when the tenth changes
        int step = _res.Minions || _res.Mods.Count == 0 ? 0 : Mathf.Clamp(Mathf.FloorToInt(_resV / max * 10f + .001f), 0, 10);
        int at = -1; for (int i = 0; i < Buffs.Count; i++) if (Buffs[i].id == _res.Name) { at = i; break; }
        if (step == _resStep && (step == 0) == (at < 0)) return;
        _resStep = step;
        if (step == 0) { if (at >= 0) { Buffs.RemoveAt(at); Game.RecalcTree(); } return; }
        float k = step / 10f * Mathf.Max(0, 1 + Game.TS["cls_resP"] / 100f);
        foreach (var kv in _res.Mods) _resMods[kv.Key] = kv.Value * k;
        if (at < 0) Buffs.Add((_res.Name, _resMods, 1e9f));
        Game.RecalcTree();
    }

    /// <summary>Technomancer: the core vents at full heat, a burst of fire around the hero; the heat resets.</summary>
    void Vent()
    {
        _resV = 0; var c = Skills.Compute("arcblaster"); c.Type = "fire"; c.Knock = 6; c.Status.Clear(); c.Status.Add(("burn", 1f, 1f, 0f));
        float dmg = c.Dmg * (_res?.Vent ?? 3);
        ClassArea(c, GlobalPosition, 4.5f, dmg); Vfx.Explosion(GlobalPosition + Vector3.Up * .6f, 4.5f); SpellStyles.Nova(GlobalPosition, 4.5f, "fire", 1.2f);
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.6f, 0), "Vent!", new Color(1f, .6f, .2f)); Rig?.Shake(.25f);
    }

    /// <summary>Every skill use (not echoes): the resource gained or spent, minion orders, the stance's element (called before the kind runs).</summary>
    void ClassOnCast(SkillCalc c)
    {
        var k = c.Def; _cformSpend = 0;
        if (k.X.ContainsKey("stanceType") && _stance >= 0) StanceElement(c);
        if (_res != null && !_res.Minions)
        {
            if (k.X.TryGetValue("spend", out var sp) && sp > 0)
            {
                float paid = Mathf.Min(_resV, sp), frac = paid / sp, more = frac * k.XOr("spendP", 50) / 100f; _resV -= paid;
                if (k.Kind == "transform") _cformSpend = more; else if (more > 0) c.Dmg *= 1 + more;
                if (paid >= 1) FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.9f, 0), $"-{Mathf.RoundToInt(paid)} {_res.Name}", _res.Col, .7f);
            }
            float g = k.XOr("gain", 0) + _res.Cast;
            if (_res.Match > 0 && _stance >= 0 && c.Type == StanceEl[_stance]) g += _res.Match;
            if (_res.Sacrifice > 0 && k.X.TryGetValue("hpCost", out var hc)) g += hc * 100f * _res.Sacrifice;
            ResGain(g);
        }
        if (k.X.TryGetValue("minionBoost", out var mb)) { _minionBoost = mb; _minionBoostT = c.Dur * BuffDurMul; foreach (var m in Minion.Live) m.Pulse(); }
        if (k.X.TryGetValue("detonate", out var det))
        {
            int n = 0;
            for (int i = Minion.Live.Count - 1; i >= 0; i--) { var m = Minion.Live[i]; ClassArea(c, m.GlobalPosition, 3.5f, c.Dmg * det); SpellStyles.Nova(m.GlobalPosition, 3.5f, c.Type, 1f); Vfx.Flash(m.GlobalPosition + Vector3.Up, Dmg.TypeColor(c.Type), 4f, 7f, .3f); m.Dismiss(); n++; }
            if (n > 0) FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.6f, 0), $"Detonate x{n}", new Color(.8f, .6f, 1f));
        }
    }

    /// <summary>Damage everything within r of a point (no skill-animation lookups: minions and auras call it often).</summary>
    static void ClassArea(SkillCalc c, Vector3 at, float r, float dmg)
    {
        foreach (var e in Enemy.All)
            if (e != null && IsInstanceValid(e) && !e.Dead && e.Active && new Vector2(e.GlobalPosition.X - at.X, e.GlobalPosition.Z - at.Z).Length() - e.Def.R * e.ScaleF() < r && Mathf.Abs(e.GlobalPosition.Y - at.Y) < 4f)
                e.TakeHit(c.Hit(dmg, at, c.Def.Crit || GD.Randf() < Game.D.CritChance() + c.CritC / 100f));
        if (dmg > 0) CorgiWorld.Area(at, r);   // a corgi in the area (CorgiWorld.Harm)
    }

    // ---------------------------------------------------------------- transform (class forms)
    SkillCalc? _cform; float _cformT, _cformTick, _cformGun, _cformSpend; ClassFormLook? _cformLook;
    /// <summary>The class form worn now ("" = none).</summary>
    public string ClassFormId => _cform != null && _cformT > 0 ? _cform.Def.Id : "";

    void ClassForm(SkillCalc c)
    {
        var k = c.Def;
        if (_cform != null) EndClassForm();
        float dur = c.Dur * BuffDurMul * (1 + Game.TS["cls_formDur"] / 100f + _cformSpend), pow = Mathf.Max(0, 1 + Game.TS["cls_formP"] / 100f);
        var mods = new Dictionary<string, float>(); foreach (var kv in k.Buff) mods[kv.Key] = kv.Value * pow;
        Buffs.RemoveAll(b => b.id == k.Id); Buffs.Add((k.Id, mods, dur)); Game.RecalcTree();
        _cform = c; _cformT = dur; _cformTick = 0; _cformGun = .5f;
        // the burst as the form takes you
        NovaAt(c, GlobalPosition, true); Vfx.Flash(GlobalPosition + Vector3.Up * 1.4f, Dmg.TypeColor(c.Type), 6f, 10f, .5f);
        SpellStyles.Buff(this, c.Type, SpellStyles.PowerOf(c) * 1.3f, Dmg.TypeColor(c.Type));
        _cformLook = new ClassFormLook { Form = k.Id, Col = Dmg.TypeColor(c.Type) }; AddChild(_cformLook);
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.8f, 0), k.Name, new Color(1, .85f, .45f)); Rig?.Shake(.3f);
    }
    void EndClassForm()
    {
        if (_cform != null) { var id = _cform.Def.Id; if (Buffs.RemoveAll(b => b.id == id) > 0) Game.RecalcTree(); }
        _cform = null; _cformT = 0; _cformLook?.Fade(); _cformLook = null;
    }
    void FormTick(float dt)
    {
        if (_cform == null) return;
        _cformT -= dt; if (_cformT <= 0 || Dead) { EndClassForm(); return; }
        if (_cformLook != null) _cformLook.Rotation = new Vector3(0, _modelYaw, 0);
        var k = _cform.Def;
        if (k.X.ContainsKey("stanceType") && _stance >= 0) { _cform.Type = StanceEl[_stance]; if (_cformLook != null) _cformLook.Stance = _stance; }
        float aura = k.XOr("aura", 0);
        if (aura > 0)
        {
            _cformTick -= dt;
            if (_cformTick <= 0) { _cformTick = k.XOr("auraTick", .5f); float r = k.XOr("auraR", 3.5f); ClassArea(_cform, GlobalPosition, r, _cform.Dmg * aura); Vfx.Ring(GlobalPosition + Vector3.Up * .15f, r, Dmg.TypeColor(_cform.Type), .3f); }
        }
        float gun = k.XOr("gun", 0);
        if (gun > 0)
        {
            _cformGun -= dt;
            if (_cformGun <= 0)
            {
                _cformGun = k.XOr("gunTick", .4f); var foe = NearestFoe(k.XOr("gunRange", 20f));
                if (foe != null)
                {
                    var side = new Vector3(Mathf.Cos(_modelYaw), 0, -Mathf.Sin(_modelYaw)) * (_gunSide = -_gunSide) * .9f;
                    var from = GlobalPosition + Vector3.Up * 2.6f + side; var dir = (foe.GlobalPosition + Vector3.Up * foe.HeightM() * .5f - from).Normalized();
                    var p = Projectile.Spawn("bolt", 'p', from, dir * 60f, _cform.Dmg * gun, 1.2f, Crit(_cform), false, 0f, false); p.Calc = _cform; p.Tint = new Color(1f, .7f, .25f);
                    Vfx.Flash(from, new Color(1f, .75f, .3f), 2f, 3f, .08f);
                }
            }
        }
        float hot = k.XOr("hot", 0);
        if (hot > 0) Hp = Mathf.Min(Game.D.MaxHp(), Hp + Game.D.MaxHp() * hot / 100f * HealIn * dt);
    }
    float _gunSide = 1;

    // ---------------------------------------------------------------- summon (minions)
    float _minionBoost, _minionBoostT;
    /// <summary>Damage multiplier for minions now: Soul Link and the tree (cls_minionP) and Empower Minions.</summary>
    public float MinionMul => Mathf.Max(0, 1 + Game.TS["cls_minionP"] / 100f) * (_minionBoostT > 0 ? 1 + _minionBoost / 100f : 1f);

    void Summon(SkillCalc c)
    {
        var k = c.Def; int n = Mathf.Max(1, c.Count); float dur = Mathf.Max(3, c.Dur) * BuffDurMul;
        for (int i = 0; i < n; i++)
        {
            float a = _modelYaw + Mathf.Pi + (n > 1 ? (i / (float)(n - 1) - .5f) * 2.2f : 0);
            var at = Ground(GlobalPosition + new Vector3(-Mathf.Sin(a), 0, -Mathf.Cos(a)) * 1.6f);
            var m = new Minion { C = c, Look = Minion.LookOf(k.Id, c.Type), Life = dur, Slot = Minion.Live.Count + i };
            Game.Root!.AddChild(m); m.GlobalPosition = at + (m.Fly ? Vector3.Up * 2f : Vector3.Zero);
            SpellStyles.Summon(at, c.Type, SpellStyles.PowerOf(c) * .8f);
        }
        while (Minion.Live.Count > MinionCap) Minion.Live[0].Dismiss();   // past the cap the oldest goes
        // the arrival: a burst around the hero
        float br = Mathf.Max(3.5f, k.XOr("burst", 3f)); ClassArea(c, GlobalPosition, br, c.Dmg); Vfx.Ring(GlobalPosition + Vector3.Up * .1f, br, Dmg.TypeColor(c.Type), .45f);
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.5f, 0), $"{k.Name} ({Minion.Live.Count}/{MinionCap})", new Color(.8f, .7f, 1f), .8f);
    }

    // ---------------------------------------------------------------- stance (Elementalist)
    int _stance = -1;
    static readonly string[] StanceEl = { "fire", "frost", "lightning", "physical" };
    static readonly string[] StanceName = { "Fire Stance", "Frost Stance", "Storm Stance", "Earth Stance" };
    static readonly string[] StanceStatus = { "burn", "chill", "shock", "weaken" };
    static readonly Dictionary<string, float>[] StanceMods =
    {
        new() { { "fireP", 15 }, { "burnChance", 10 } },
        new() { { "frostP", 15 }, { "def", 8 }, { "chillChance", 10 } },
        new() { { "lightningP", 15 }, { "castSpd", 10 }, { "shockChance", 10 } },
        new() { { "physicalP", 15 }, { "def", 15 }, { "tenacity", 20 } },
    };
    /// <summary>The Elementalist's stance now ("" = none).</summary>
    public string StanceNow => _stance >= 0 ? StanceName[_stance] : "";

    void Stance(SkillCalc c)
    {
        _stance = (_stance + 1) % 4;
        for (int i = Buffs.Count - 1; i >= 0; i--) if (Buffs[i].id is "Fire Stance" or "Frost Stance" or "Storm Stance" or "Earth Stance") Buffs.RemoveAt(i);
        Buffs.Add((StanceName[_stance], StanceMods[_stance], 1e9f)); Game.RecalcTree();
        if (_res != null && !_res.Minions) _resV *= .5f;   // shifting halves Attunement
        StanceElement(c); NovaAt(c, GlobalPosition, true);
        SpellStyles.Buff(this, c.Type, 1f, Dmg.TypeColor(c.Type));
        FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.6f, 0), StanceName[_stance], Dmg.TypeColor(c.Type));
    }
    void StanceElement(SkillCalc c)
    {
        c.Type = StanceEl[_stance]; c.Status.Add((StanceStatus[_stance], 1f, 1f, 0f));
        if (_stance == 3) c.Knock = Mathf.Max(c.Knock, 5);
    }
}

/// <summary>
/// 2026-12-06 (owner: "most spells not working underground"): the floor under a point for skills and their effects. World.GroundAt is the
/// land's smooth SURFACE height, so in caves, mines, cellars and under roofs every placed skill (zones, strikes, leaps, summons, novas'
/// rings, the aim disc) was put on the grass far above the hero, and the area checks (|dy| &lt; 4 m) then missed every foe below.
/// Order: the dungeon's own floor height; the loaded blocks near the point's own height (BlockWorld.StandTop: caves, mines, houses);
/// below the land's surface (a column not loaded, another area): the point's own height; otherwise the surface.
/// </summary>
public static class SkillGround
{
    public static float Y(Vector3 p)
    {
        if (Dungeon.Active) return p.Y;
        if (BlockWorld.StandTop(p.X, p.Z, p.Y + .3f) is float t) return t;
        float g = World.GroundAt(p.X, p.Z);
        if (g < -50f || p.Y < g - 1.5f) return p.Y;
        return g;
    }
    public static Vector3 At(Vector3 p) => new(p.X, Y(p), p.Z);
}

/// <summary>The class resource bar, centred over the hotbar (drawn only when the shown number changes).</summary>
public partial class ClassResBar : Control
{
    public Player P = null!; int _shown = -1, _shownMax = -1;
    public override void _Ready() { MouseFilter = MouseFilterEnum.Ignore; SetAnchorsPreset(LayoutPreset.CenterBottom); Size = new Vector2(240, 22); Position = new Vector2(-120, -136); }
    public override void _Process(double delta)
    {
        if (!IsInstanceValid(P) || P.Res == null) { if (Visible) Visible = false; return; }
        int v = Mathf.RoundToInt(P.ResValue), m = Mathf.RoundToInt(P.ResMax);
        if (v != _shown || m != _shownMax) { _shown = v; _shownMax = m; QueueRedraw(); }
    }
    public override void _Draw()
    {
        var r = P.Res; if (r == null) return;
        float f = Mathf.Clamp(P.ResValue / Mathf.Max(1, P.ResMax), 0, 1);
        DrawRect(new Rect2(0, 6, 240, 12), new Color(0, 0, 0, .55f));
        if (r.Minions) { int cap = Mathf.Max(1, _shownMax); float w = 240f / cap; for (int i = 0; i < cap; i++) DrawRect(new Rect2(i * w + 2, 8, w - 4, 8), i < _shown ? r.Col : new Color(r.Col, .2f)); }
        else { DrawRect(new Rect2(2, 8, 236 * f, 8), r.Col); for (int i = 1; i < 10; i++) DrawLine(new Vector2(i * 24, 8), new Vector2(i * 24, 16), new Color(0, 0, 0, .35f)); }
        var font = ThemeDB.FallbackFont; string t = r.Minions ? $"{r.Name} {_shown}/{_shownMax}" : $"{r.Name} {_shown}";
        DrawString(font, new Vector2(4, 4), t, HorizontalAlignment.Left, -1, 12, Colors.White);
    }
}

/// <summary>A class form's look, built on the hero out of simple toy shapes: wings, ears and tail, horns, a halo, a mech frame, elemental orbs.</summary>
public partial class ClassFormLook : Node3D
{
    public string Form = ""; public Color Col = Colors.White; public int Stance = -1;
    Node3D? _wl, _wr, _spin, _tail; readonly List<MeshInstance3D> _orbs = new(); float _t; bool _fading;
    static readonly Color[] OrbCol = { new(1f, .45f, .12f), new(.55f, .85f, 1f), new(.85f, .75f, 1f), new(.6f, .45f, .25f) };

    static StandardMaterial3D Mat(Color c, float glow = 0, float alpha = 1) => new()
    {
        AlbedoColor = new Color(c, alpha), Roughness = .6f, EmissionEnabled = glow > 0, Emission = c, EmissionEnergyMultiplier = glow,
        Transparency = alpha < 1 ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled,
    };
    static MeshInstance3D Part(Node3D to, Mesh m, Material mat, Vector3 pos, Vector3 rot = default, Vector3? scale = null)
    {
        var mi = new MeshInstance3D { Mesh = m, MaterialOverride = mat, Position = pos, Rotation = rot, Scale = scale ?? Vector3.One, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off }; to.AddChild(mi); return mi;
    }
    Node3D Wing(float side, Material mat, float span, int feathers, bool bat)
    {
        var w = new Node3D { Position = new Vector3(.18f * side, 1.35f, .28f) }; AddChild(w);
        for (int i = 0; i < feathers; i++)
        {
            float f = i / (float)Mathf.Max(1, feathers - 1);
            var size = bat ? new Vector3(span * .45f, .7f - f * .25f, .04f) : new Vector3(span * (.55f - f * .2f), .2f, .05f);
            Part(w, new BoxMesh { Size = size }, mat, new Vector3(side * span * (.3f + f * .25f), .25f - f * (bat ? .25f : .4f), .05f), new Vector3(0, 0, side * (bat ? .35f - f * .5f : .5f - f * .3f)));
        }
        return w;
    }

    public override void _Ready()
    {
        switch (Form)
        {
            case "nightlord":
            {
                var m = Mat(new Color(.25f, .04f, .08f)); _wl = Wing(-1, m, 1.6f, 3, true); _wr = Wing(1, m, 1.6f, 3, true);
                Part(this, new BoxMesh { Size = new Vector3(.9f, .5f, .06f) }, Mat(new Color(.55f, .05f, .1f)), new Vector3(0, 1.45f, .3f), new Vector3(-.3f, 0, 0));   // high collar
                _spin = new Node3D { Position = Vector3.Up * 1.3f }; AddChild(_spin);
                var bat = Mat(new Color(.12f, .05f, .08f), .2f);
                for (int i = 0; i < 6; i++) { float a = i * Mathf.Tau / 6; _orbs.Add(Part(_spin, new PrismMesh { Size = new Vector3(.45f, .18f, .12f) }, bat, new Vector3(Mathf.Cos(a) * 2.6f, Mathf.Sin(i) * .4f, Mathf.Sin(a) * 2.6f), new Vector3(0, -a, 0))); }
                break;
            }
            case "moonform":
            {
                var fur = Mat(new Color(.45f, .32f, .22f)); var dark = Mat(new Color(.25f, .17f, .12f));
                Part(this, new PrismMesh { Size = new Vector3(.22f, .34f, .1f) }, fur, new Vector3(-.26f, 2.05f, 0), new Vector3(0, 0, .25f));
                Part(this, new PrismMesh { Size = new Vector3(.22f, .34f, .1f) }, fur, new Vector3(.26f, 2.05f, 0), new Vector3(0, 0, -.25f));
                _tail = new Node3D { Position = new Vector3(0, .85f, .3f) }; AddChild(_tail);
                Part(_tail, new CapsuleMesh { Radius = .13f, Height = .85f }, fur, new Vector3(0, .1f, .35f), new Vector3(1.0f, 0, 0));
                Part(_tail, new SphereMesh { Radius = .12f, Height = .24f }, dark, new Vector3(0, .32f, .7f));
                var claw = Mat(new Color(1f, .9f, .8f), .8f);
                for (int s = -1; s <= 1; s += 2) for (int i = 0; i < 3; i++) Part(this, new PrismMesh { Size = new Vector3(.05f, .3f, .05f) }, claw, new Vector3(s * (.48f + i * .05f), .85f, -.18f), new Vector3(-1.2f, 0, 0));
                Part(this, new BoxMesh { Size = new Vector3(.8f, .45f, .5f) }, Mat(new Color(.45f, .32f, .22f), 0, .85f), new Vector3(0, 1.2f, .05f));   // fur mantle
                break;
            }
            case "mechpilot":
            {
                var plate = Mat(new Color(.95f, .6f, .15f)); var steel = Mat(new Color(.4f, .45f, .5f)); var glass = Mat(new Color(.4f, .9f, 1f), 1.5f, .35f);
                Part(this, new BoxMesh { Size = new Vector3(1.5f, .25f, 1.2f) }, plate, new Vector3(0, .55f, 0));   // hips
                for (int s = -1; s <= 1; s += 2)
                {
                    Part(this, new BoxMesh { Size = new Vector3(.38f, .6f, .5f) }, steel, new Vector3(s * .62f, .3f, 0));                 // legs
                    Part(this, new BoxMesh { Size = new Vector3(.5f, .18f, .75f) }, plate, new Vector3(s * .62f, .06f, -.08f));          // feet
                    Part(this, new BoxMesh { Size = new Vector3(.4f, .4f, .5f) }, plate, new Vector3(s * .9f, 1.75f, .1f));              // shoulders
                    Part(this, new CylinderMesh { TopRadius = .11f, BottomRadius = .13f, Height = .9f }, steel, new Vector3(s * .9f, 2.05f, -.15f), new Vector3(Mathf.Pi / 2, 0, 0));   // cannons
                    Part(this, new BoxMesh { Size = new Vector3(.3f, .7f, .3f) }, steel, new Vector3(s * 1.05f, 1.25f, -.1f));            // arms
                    Part(this, new BoxMesh { Size = new Vector3(.4f, .35f, .45f) }, plate, new Vector3(s * 1.05f, .8f, -.15f));           // fists
                }
                Part(this, new BoxMesh { Size = new Vector3(1.3f, 1.3f, .2f) }, plate, new Vector3(0, 1.3f, .55f));   // backplate
                Part(this, new SphereMesh { Radius = 1.05f, Height = 1.6f }, glass, new Vector3(0, 1.45f, -.05f));     // canopy
                _spin = new Node3D { Position = new Vector3(0, 2.2f, .55f) }; AddChild(_spin);
                Part(_spin, new CylinderMesh { TopRadius = .06f, BottomRadius = .06f, Height = .5f }, steel, Vector3.Zero); Part(_spin, new SphereMesh { Radius = .1f, Height = .2f }, Mat(new Color(1f, .3f, .2f), 3f), Vector3.Up * .3f);   // antenna
                break;
            }
            case "ascension":
            {
                var white = Mat(new Color(1f, .98f, .9f), .6f);
                _wl = Wing(-1, white, 1.5f, 5, false); _wr = Wing(1, white, 1.5f, 5, false);
                _spin = new Node3D { Position = Vector3.Up * 2.35f }; AddChild(_spin);
                Part(_spin, new TorusMesh { InnerRadius = .3f, OuterRadius = .38f, Rings = 24, RingSegments = 6 }, Mat(new Color(1f, .88f, .4f), 3f), Vector3.Zero);
                break;
            }
            case "demonform":
            {
                var horn = Mat(new Color(.2f, .12f, .1f)); var fire = Mat(new Color(1f, .35f, .08f), 2.2f, .85f);
                for (int s = -1; s <= 1; s += 2)
                {
                    Part(this, new CylinderMesh { TopRadius = 0, BottomRadius = .09f, Height = .45f }, horn, new Vector3(s * .22f, 2.05f, -.02f), new Vector3(-.3f, 0, -s * .5f));
                    Part(this, new CylinderMesh { TopRadius = 0, BottomRadius = .05f, Height = .25f }, horn, new Vector3(s * .36f, 2.28f, .02f), new Vector3(.2f, 0, -s * 1.2f));
                }
                _wl = Wing(-1, fire, 1.4f, 3, true); _wr = Wing(1, fire, 1.4f, 3, true);
                _tail = new Node3D { Position = new Vector3(0, .8f, .3f) }; AddChild(_tail);
                Part(_tail, new CylinderMesh { TopRadius = .03f, BottomRadius = .08f, Height = .9f }, Mat(new Color(.5f, .08f, .06f)), new Vector3(0, -.05f, .4f), new Vector3(1.2f, 0, 0));
                Part(_tail, new PrismMesh { Size = new Vector3(.22f, .22f, .06f) }, Mat(new Color(.5f, .08f, .06f)), new Vector3(0, -.2f, .85f), new Vector3(1.5f, 0, 0));
                break;
            }
            case "elementalavatar":
            {
                _spin = new Node3D { Position = Vector3.Up * 1.4f }; AddChild(_spin);
                for (int i = 0; i < 4; i++) { float a = i * Mathf.Tau / 4; _orbs.Add(Part(_spin, new SphereMesh { Radius = .26f, Height = .52f }, Mat(OrbCol[i], 2.5f), new Vector3(Mathf.Cos(a) * 1.5f, 0, Mathf.Sin(a) * 1.5f))); }
                _spin.AddChild(new OmniLight3D { LightColor = Col, OmniRange = 5f, LightEnergy = 1f, ShadowEnabled = false });
                break;
            }
            default:
                _spin = new Node3D { Position = Vector3.Up * .1f }; AddChild(_spin);
                Part(_spin, new TorusMesh { InnerRadius = 1.3f, OuterRadius = 1.45f, Rings = 32, RingSegments = 4 }, Mat(Col, 2f, .6f), Vector3.Zero);
                break;
        }
        Scale = Vector3.One * .05f; CreateTween().TweenProperty(this, "scale", Vector3.One, .25f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta; _t += dt;
        float flap = Mathf.Sin(_t * (Form == "nightlord" ? 9f : 5f)) * .35f;
        if (_wl != null) _wl.Rotation = new Vector3(0, .35f + flap, 0);
        if (_wr != null) _wr.Rotation = new Vector3(0, -.35f - flap, 0);
        if (_tail != null) _tail.Rotation = new Vector3(0, Mathf.Sin(_t * 4f) * .5f, 0);
        if (_spin != null) _spin.Rotation = new Vector3(0, _t * (Form == "nightlord" ? 3.5f : Form == "mechpilot" ? 0 : 1.6f), 0);
        if (Form == "elementalavatar" && Stance >= 0)
            for (int i = 0; i < _orbs.Count; i++) { float s = i == Stance ? 1.5f + Mathf.Sin(_t * 6f) * .15f : .9f; _orbs[i].Scale = new Vector3(s, s, s); }
    }

    public void Fade()
    {
        if (_fading) return; _fading = true;
        var tw = CreateTween(); tw.TweenProperty(this, "scale", Vector3.One * .05f, .3f); tw.TweenCallback(Callable.From(QueueFree));
    }
}

/// <summary>A summoned minion: hunts the nearest foe near the hero, strikes or shoots it, follows the hero when there is none, and leaves when its time runs out.</summary>
public partial class Minion : Node3D
{
    /// <summary>Every minion alive, oldest first (the cap dismisses from the front).</summary>
    public static readonly List<Minion> Live = new();
    public SkillCalc C = null!; public string Look = "skeleton"; public float Life = 15; public int Slot;
    public bool Fly => Look is "drone" or "phoenix" or "imp";
    bool Ranged => C.Def.XOr("ranged", 0) > 0;
    Enemy? _tgt; float _t, _seek, _atk, _bob, _lunge; bool _gone; Node3D _body = null!; Node3D? _wl, _wr, _rotor;

    public static string LookOf(string id, string type) => id switch
    {
        "raisedead" => "skeleton", "packcall" => "wolf", "spiritwolves" => "spiritwolf", "shadowclone" => "clone",
        "attackdrones" => "drone", "summonimp" => "imp", "summongolem" => "golem", "callphoenix" => "phoenix",
        _ => type == "fire" ? "imp" : "skeleton",
    };

    static StandardMaterial3D Mat(Color c, float glow = 0, float alpha = 1) => new()
    {
        AlbedoColor = new Color(c, alpha), Roughness = .6f, EmissionEnabled = glow > 0, Emission = c, EmissionEnergyMultiplier = glow,
        Transparency = alpha < 1 ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled,
    };
    MeshInstance3D P(Node3D to, Mesh m, Material mat, Vector3 pos, Vector3 rot = default)
    {
        var mi = new MeshInstance3D { Mesh = m, MaterialOverride = mat, Position = pos, Rotation = rot }; to.AddChild(mi); return mi;
    }

    public override void _Ready()
    {
        Live.Add(this); _body = new Node3D(); AddChild(_body); _atk = .4f + Slot * .15f;
        switch (Look)
        {
            case "skeleton":
            {
                var bone = Mat(new Color(.92f, .9f, .82f)); var eye = Mat(new Color(.4f, 1f, .6f), 3f);
                P(_body, new CapsuleMesh { Radius = .2f, Height = .9f }, bone, Vector3.Up * .65f); P(_body, new SphereMesh { Radius = .28f, Height = .56f }, bone, Vector3.Up * 1.3f);
                P(_body, new SphereMesh { Radius = .05f, Height = .1f }, eye, new Vector3(-.1f, 1.33f, -.24f)); P(_body, new SphereMesh { Radius = .05f, Height = .1f }, eye, new Vector3(.1f, 1.33f, -.24f));
                P(_body, new BoxMesh { Size = new Vector3(.06f, .06f, .7f) }, Mat(new Color(.55f, .5f, .45f)), new Vector3(.3f, .7f, -.3f));
                break;
            }
            case "wolf": case "spiritwolf":
            {
                bool sp = Look == "spiritwolf"; var fur = sp ? Mat(new Color(.55f, .85f, 1f), 1.8f, .65f) : Mat(new Color(.4f, .36f, .32f)); var dark = sp ? fur : Mat(new Color(.22f, .2f, .18f));
                P(_body, new BoxMesh { Size = new Vector3(.45f, .45f, 1f) }, fur, Vector3.Up * .6f); P(_body, new BoxMesh { Size = new Vector3(.38f, .36f, .42f) }, fur, new Vector3(0, .85f, -.6f));
                P(_body, new BoxMesh { Size = new Vector3(.2f, .18f, .25f) }, dark, new Vector3(0, .78f, -.88f));
                P(_body, new PrismMesh { Size = new Vector3(.12f, .18f, .06f) }, dark, new Vector3(-.12f, 1.1f, -.55f)); P(_body, new PrismMesh { Size = new Vector3(.12f, .18f, .06f) }, dark, new Vector3(.12f, 1.1f, -.55f));
                for (int i = 0; i < 4; i++) P(_body, new BoxMesh { Size = new Vector3(.12f, .42f, .12f) }, dark, new Vector3(i % 2 == 0 ? -.15f : .15f, .2f, i < 2 ? -.35f : .35f));
                P(_body, new BoxMesh { Size = new Vector3(.12f, .12f, .5f) }, fur, new Vector3(0, .8f, .7f), new Vector3(.6f, 0, 0));
                break;
            }
            case "clone":
            {
                var cloth = Mat(new Color(.12f, .12f, .18f), 0, .85f);
                P(_body, new CapsuleMesh { Radius = .25f, Height = 1f }, cloth, Vector3.Up * .6f); P(_body, new SphereMesh { Radius = .36f, Height = .72f }, cloth, Vector3.Up * 1.35f);
                P(_body, new BoxMesh { Size = new Vector3(.5f, .1f, .5f) }, Mat(new Color(.75f, .12f, .12f)), Vector3.Up * 1.05f);   // scarf
                P(_body, new BoxMesh { Size = new Vector3(.05f, .05f, .55f) }, Mat(new Color(.8f, .85f, .9f), .6f), new Vector3(.32f, .75f, -.3f));
                break;
            }
            case "drone":
            {
                P(_body, new SphereMesh { Radius = .28f, Height = .4f }, Mat(new Color(.95f, .6f, .15f)), Vector3.Zero);
                P(_body, new SphereMesh { Radius = .1f, Height = .2f }, Mat(new Color(.4f, .9f, 1f), 3f), new Vector3(0, -.05f, -.24f));
                _rotor = new Node3D { Position = Vector3.Up * .22f }; _body.AddChild(_rotor);
                P(_rotor, new BoxMesh { Size = new Vector3(.9f, .03f, .08f) }, Mat(new Color(.35f, .38f, .42f)), Vector3.Zero); P(_rotor, new BoxMesh { Size = new Vector3(.08f, .03f, .9f) }, Mat(new Color(.35f, .38f, .42f)), Vector3.Zero);
                break;
            }
            case "imp":
            {
                var skin = Mat(new Color(.9f, .25f, .15f)); var horn = Mat(new Color(.25f, .15f, .12f));
                P(_body, new SphereMesh { Radius = .32f, Height = .64f }, skin, Vector3.Zero); P(_body, new SphereMesh { Radius = .06f, Height = .12f }, Mat(new Color(1f, .9f, .3f), 3f), new Vector3(-.12f, .08f, -.28f)); P(_body, new SphereMesh { Radius = .06f, Height = .12f }, Mat(new Color(1f, .9f, .3f), 3f), new Vector3(.12f, .08f, -.28f));
                P(_body, new CylinderMesh { TopRadius = 0, BottomRadius = .06f, Height = .22f }, horn, new Vector3(-.15f, .33f, 0), new Vector3(0, 0, .3f)); P(_body, new CylinderMesh { TopRadius = 0, BottomRadius = .06f, Height = .22f }, horn, new Vector3(.15f, .33f, 0), new Vector3(0, 0, -.3f));
                _wl = new Node3D { Position = new Vector3(-.25f, .1f, .15f) }; _body.AddChild(_wl); P(_wl, new BoxMesh { Size = new Vector3(.45f, .25f, .03f) }, horn, new Vector3(-.22f, 0, 0));
                _wr = new Node3D { Position = new Vector3(.25f, .1f, .15f) }; _body.AddChild(_wr); P(_wr, new BoxMesh { Size = new Vector3(.45f, .25f, .03f) }, horn, new Vector3(.22f, 0, 0));
                _body.AddChild(new OmniLight3D { LightColor = new Color(1f, .5f, .2f), OmniRange = 3f, LightEnergy = .8f, ShadowEnabled = false });
                break;
            }
            case "golem":
            {
                var rock = Mat(new Color(.55f, .52f, .48f)); var moss = Mat(new Color(.4f, .6f, .3f)); var rune = Mat(new Color(.5f, .9f, 1f), 2.5f);
                P(_body, new BoxMesh { Size = new Vector3(1.3f, 1.1f, .9f) }, rock, Vector3.Up * 1.35f); P(_body, new BoxMesh { Size = new Vector3(.6f, .5f, .55f) }, rock, Vector3.Up * 2.15f);
                P(_body, new BoxMesh { Size = new Vector3(.4f, .1f, .05f) }, rune, new Vector3(0, 2.2f, -.28f)); P(_body, new BoxMesh { Size = new Vector3(1.32f, .2f, .92f) }, moss, Vector3.Up * 1.85f);
                for (int s = -1; s <= 1; s += 2) { P(_body, new BoxMesh { Size = new Vector3(.45f, 1f, .45f) }, rock, new Vector3(s * .9f, 1.1f, 0)); P(_body, new BoxMesh { Size = new Vector3(.45f, .8f, .5f) }, rock, new Vector3(s * .35f, .4f, 0)); }
                break;
            }
            case "phoenix":
            {
                var fire = Mat(new Color(1f, .55f, .12f), 2.5f); var gold = Mat(new Color(1f, .85f, .3f), 2f);
                P(_body, new SphereMesh { Radius = .35f, Height = .7f }, fire, Vector3.Zero); P(_body, new SphereMesh { Radius = .22f, Height = .44f }, gold, new Vector3(0, .25f, -.35f));
                P(_body, new PrismMesh { Size = new Vector3(.1f, .2f, .1f) }, gold, new Vector3(0, .22f, -.6f), new Vector3(-Mathf.Pi / 2, 0, 0));
                P(_body, new BoxMesh { Size = new Vector3(.3f, .06f, .9f) }, fire, new Vector3(0, -.05f, .6f), new Vector3(-.3f, 0, 0));
                _wl = new Node3D { Position = new Vector3(-.3f, .1f, 0) }; _body.AddChild(_wl); P(_wl, new BoxMesh { Size = new Vector3(1f, .06f, .45f) }, fire, new Vector3(-.5f, 0, 0));
                _wr = new Node3D { Position = new Vector3(.3f, .1f, 0) }; _body.AddChild(_wr); P(_wr, new BoxMesh { Size = new Vector3(1f, .06f, .45f) }, fire, new Vector3(.5f, 0, 0));
                _body.AddChild(new OmniLight3D { LightColor = new Color(1f, .6f, .2f), OmniRange = 5f, LightEnergy = 1.2f, ShadowEnabled = false });
                break;
            }
        }
        if (C.Def.XOr("big", 0) > 0 && Look != "golem") _body.Scale = Vector3.One * 1.5f;
        _body.Scale *= .05f; CreateTween().TweenProperty(_body, "scale", _body.Scale * 20f, .3f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
    }

    public override void _ExitTree() => Live.Remove(this);

    public void Pulse() { if (!_gone) Vfx.Ring(GlobalPosition + Vector3.Up * .2f, 1.2f, new Color(.8f, .6f, 1f), .4f); }

    public void Dismiss()
    {
        if (_gone) return; _gone = true; Live.Remove(this);
        Vfx.Flash(GlobalPosition + Vector3.Up, Dmg.TypeColor(C.Type), 2f, 3f, .25f);
        var tw = CreateTween(); tw.TweenProperty(_body, "scale", Vector3.One * .02f, .25f); tw.TweenCallback(Callable.From(QueueFree));
    }

    float GroundY(Vector3 p, Player pl) => SkillGround.Y(new Vector3(p.X, Fly ? GlobalPosition.Y - 2.2f : GlobalPosition.Y + .5f, p.Z));   // (the floor near the minion: caves too)

    public override void _Process(double delta)
    {
        if (_gone) return;
        float dt = (float)delta; _t += dt; var pl = Player.Instance;
        if (pl == null || !IsInstanceValid(pl) || pl.Dead || _t > Life || GlobalPosition.DistanceSquaredTo(pl.GlobalPosition) > 60f * 60f) { Dismiss(); return; }
        // a new target four times a second: the nearest foe within 22 m of the hero
        _seek -= dt;
        if (_seek <= 0 || _tgt == null || !IsInstanceValid(_tgt) || _tgt.Dead)
        {
            _seek = .25f; _tgt = null; float bd = 22f * 22f; var hp = pl.GlobalPosition;
            foreach (var e in Enemy.All)
                if (e != null && IsInstanceValid(e) && !e.Dead && e.Active && !e.Def.Flee) { float d = e.GlobalPosition.DistanceSquaredTo(hp); if (d < bd) { bd = d; _tgt = e; } }
        }
        Vector3 goal; float speed = C.Def.XOr("speed", 8f);
        float hover = Fly ? 2.2f : 0;
        if (_tgt != null)
        {
            var tp = _tgt.GlobalPosition; var to = tp - GlobalPosition; to.Y = 0; float dist = to.Length(), reach = Ranged ? 9f : 1.3f + _tgt.Def.R * _tgt.ScaleF();
            goal = dist > reach ? GlobalPosition + to / Mathf.Max(.01f, dist) * Mathf.Min(speed * dt, dist - reach) : GlobalPosition;
            if (dist > .05f) _body.Rotation = new Vector3(0, Util.YawTo(to.X, to.Z), 0);
            _atk -= dt;
            if (_atk <= 0 && dist <= reach + .4f) { _atk = C.Def.XOr("atk", 1f); Strike(tp + Vector3.Up * _tgt.HeightM() * .5f, pl); }
        }
        else
        {
            // follow: a slot behind the hero
            float a = pl.Rotation.Y + Mathf.Pi + (Slot % 5 - 2) * .6f; var slot = pl.GlobalPosition + new Vector3(-Mathf.Sin(a), 0, -Mathf.Cos(a)) * (2f + Slot / 5);
            var to = slot - GlobalPosition; to.Y = 0; float dist = to.Length();
            goal = dist > .4f ? GlobalPosition + to / dist * Mathf.Min(speed * 1.2f * dt, dist) : GlobalPosition;
            if (dist > .4f) _body.Rotation = new Vector3(0, Util.YawTo(to.X, to.Z), 0);
        }
        float gy = GroundY(goal, pl) + hover;
        goal.Y = Mathf.Lerp(GlobalPosition.Y, gy, Mathf.Min(1, dt * 10f));
        GlobalPosition = goal;
        // a little life: a bob, flapping wings, a spinning rotor, a lunge when striking
        _bob += dt * (Fly ? 4f : 9f); _lunge = Mathf.Max(0, _lunge - dt * 4f);
        _body.Position = new Vector3(0, Fly ? Mathf.Sin(_bob) * .15f : Mathf.Abs(Mathf.Sin(_bob)) * .06f, 0) + _body.Basis.Z * -_lunge;
        if (_wl != null) _wl.Rotation = new Vector3(0, 0, Mathf.Sin(_t * 14f) * .6f);
        if (_wr != null) _wr.Rotation = new Vector3(0, 0, -Mathf.Sin(_t * 14f) * .6f);
        if (_rotor != null) _rotor.Rotation = new Vector3(0, _t * 30f, 0);
    }

    void Strike(Vector3 at, Player pl)
    {
        float dmg = C.Dmg * pl.MinionMul; bool crit = C.Def.Crit || GD.Randf() < Game.D.CritChance() + C.CritC / 100f;
        if (Ranged)
        {
            var from = GlobalPosition + Vector3.Up * (Fly ? 0 : .8f); var dir = (at - from).Normalized();
            var p = Projectile.Spawn(C.Type == "fire" ? "fire" : "bolt", 'p', from, dir * 34f, dmg, 1.4f, crit, false, C.Radius, false); p.Calc = C; p.Tint = Dmg.TypeColor(C.Type);
        }
        else
        {
            if (_tgt == null || !IsInstanceValid(_tgt)) return;
            _tgt.TakeHit(C.Hit(dmg, GlobalPosition, crit)); _lunge = .35f;
            if (Look == "golem") { Vfx.Ring(at with { Y = GlobalPosition.Y + .1f }, 2f, new Color(.6f, .55f, .45f), .3f); pl.Rig?.Shake(.06f); }
        }
    }
}
