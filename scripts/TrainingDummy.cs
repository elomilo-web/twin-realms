using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Training dummies (data/training.json). A dummy is a real <see cref="Enemy"/> (group "enemies", so Tab / lock-on, auto target, swings,
/// shots, spells and skill areas all find it) of the enemies.json type "trainingDummy" with <see cref="Enemy.IsDummy"/> set: Enemy.TakeHit
/// hands its hits to <see cref="Enemy.DummyHit"/> and Enemy._PhysicsProcess runs <see cref="Enemy.DummyTick"/> instead of the AI, so it never
/// moves, attacks, aggroes, dies, drops loot, gives experience or counts for quests. It takes statuses like a monster and shows damage numbers.
/// A DPS meter floats above it (and shows in the target bar). The dummies are local to each machine (never networked): each player measures
/// their own damage. Town dummies stand in Oakhaven; a placed "Training Dummy" (data/placeables.json "dummy") becomes one where it stands.
/// The manager node lives under the World node, not under World.Over, so the dummies are never indexed as network enemies.
/// </summary>
public partial class TrainingDummies : Node3D
{
    static TrainingDummies? _i;
    static JsonDocument? _cfg;
    public static JsonElement Cfg => (_cfg ??= JsonUtil.Load("res://data/training.json")).RootElement;
    public static string EnemyType => JsonUtil.S(Cfg, "enemy", "trainingDummy");
    public static float Window => Mathf.Max(1f, JsonUtil.F(Cfg, "window", 5f));
    public static float ResetAfter => Mathf.Max(1f, JsonUtil.F(Cfg, "resetAfter", 6f));
    public static float ShowRange => JsonUtil.F(Cfg, "showRange", 16f);
    public static string Model => JsonUtil.S(Cfg, "model", "kk_made/dummy");
    public static float Height => Mathf.Max(.5f, JsonUtil.F(Cfg, "height", 1.8f));

    readonly Dictionary<ulong, Enemy> _placed = new();   // placed node instance id -> its dummy
    readonly HashSet<string> _kinds = new();
    float _scanT;

    /// <summary>Builder.BuildAll: the town dummies, and the manager that turns placed dummies into real ones.</summary>
    public static void Build(Node3D over)
    {
        if (Net.Dedicated) return;
        if (_i != null && IsInstanceValid(_i)) _i.QueueFree();
        var parent = over.GetParent() ?? Game.Root; if (parent == null) return;
        _i = new TrainingDummies { Name = "TrainingDummies" }; parent.AddChild(_i);
        try
        {
            if (Cfg.TryGetProperty("placeables", out var pl) && pl.ValueKind == JsonValueKind.Array) foreach (var p in pl.EnumerateArray()) _i._kinds.Add(p.GetString() ?? "");
            if (Cfg.TryGetProperty("town", out var town) && town.ValueKind == JsonValueKind.Array)
                foreach (var t in town.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.Array || t.GetArrayLength() < 2) continue;
                    float x = t[0].GetSingle(), z = t[1].GetSingle(), yaw = t.GetArrayLength() > 2 ? Mathf.DegToRad(t[2].GetSingle()) : 0f;
                    var e = Make(_i, World.OnGround(x, z), yaw, false, null); e.DummySnap = true;
                }
        }
        catch (Exception ex) { GD.PushWarning("[DUMMY] training.json: " + ex.Message); }
    }

    /// <summary>A dummy enemy at a spot (bodiless: the placed model is its body).</summary>
    public static Enemy Make(Node parent, Vector3 at, float yaw, bool bodiless, Node3D? prop)
    {
        string type = EnemyType; var def = EnemyDb.Get(type).Clone();
        if (!EnemyDb.Has(type)) { def.N = "Training Dummy"; def.Hp = 100000; def.Armor = 0; def.Mr = 0; def.Xp = 0; def.NoLoot = true; }
        def.Dmg = 0; def.Spd = 0; def.Aggro = 0; def.Xp = 0; def.NoLoot = true; def.Drops = null; def.Boss = false; def.Flee = false;
        var e = new Enemy { Type = type, DefOverride = def, IsDummy = true, DummyBodiless = bodiless, DummyProp = prop, AnyRealm = true, NoLeash = true, Level = Math.Max(1, Game.D.Level), Position = at, Rotation = new Vector3(0, yaw, 0), Name = "TrainingDummy" };
        parent.AddChild(e); return e;
    }

    public override void _PhysicsProcess(double delta)
    {
        _scanT -= (float)delta; if (_scanT > 0) return; _scanT = .5f;
        if (_kinds.Count == 0) return;
        // placed dummies: a real target where each one stands; gone with it
        var seen = new HashSet<ulong>();
        foreach (var n in PlacedItems.Live)
        {
            if (n.R.Kind != "pl" || !_kinds.Contains(n.R.Pl) || !n.IsInsideTree()) continue;
            ulong id = n.GetInstanceId(); seen.Add(id);
            if (_placed.TryGetValue(id, out var have) && IsInstanceValid(have)) continue;
            _placed[id] = Make(this, n.GlobalPosition, n.Rotation.Y, true, n);
        }
        foreach (var k in _placed.Keys.ToList())
            if (!seen.Contains(k)) { if (IsInstanceValid(_placed[k])) _placed[k].QueueFree(); _placed.Remove(k); }
    }
}

/// <summary>The DPS meter of one dummy.</summary>
public sealed class DummyMeter
{
    public readonly List<(float t, float d)> Win = new();
    public readonly Dictionary<string, float> ByType = new();
    public float Total, Biggest, Dot, Start = -1, Last; public int Hits; public bool BigCrit;
    public string Summary = "";
    public bool Live => Hits > 0;
    public void Add(float now, float dmg, string type, bool crit, bool dot)
    {
        if (Start < 0) Start = now; Last = now; Total += dmg; Hits++;
        if (dmg > Biggest) { Biggest = dmg; BigCrit = crit; }
        string k = dot ? "dot" : type; ByType[k] = ByType.GetValueOrDefault(k) + dmg; if (dot) Dot += dmg;
        Win.Add((now, dmg));
    }
    /// <summary>Damage per second over the rolling window (a fight shorter than the window counts its own length, at least one second).</summary>
    public float Dps(float now)
    {
        float w = TrainingDummies.Window; Win.RemoveAll(x => x.t < now - w);
        float sum = 0; foreach (var x in Win) sum += x.d;
        return Hits == 0 ? 0 : sum / Mathf.Clamp(now - Start, 1f, w);
    }
    public float Elapsed => Hits == 0 ? 0 : Mathf.Max(0, Last - Start);
    public float Avg => Hits == 0 ? 0 : Total / Mathf.Max(1f, Elapsed);
    public void Reset()
    {
        if (Hits > 0) Summary = $"Last: {Avg:N0} DPS   {Total:N0} damage in {Elapsed:0.0} s   biggest {Biggest:N0}";
        Win.Clear(); ByType.Clear(); Total = Biggest = Dot = 0; Start = -1; Last = 0; Hits = 0; BigCrit = false;
    }
    public string Split()
    {
        if (Total <= 0) return "";
        return string.Join("   ", ByType.OrderByDescending(kv => kv.Value).Take(4).Select(kv => $"{Name(kv.Key)} {kv.Value / Total * 100f:0}%"));
        static string Name(string k) => k == "dot" ? "DoT" : k.Length > 0 ? char.ToUpper(k[0]) + k[1..] : k;
    }
}

public partial class Enemy
{
    /// <summary>A training dummy (TrainingDummy.cs): no AI, never dies; hits feed its DPS meter. Also any enemy of the dummy type (an admin /spawn).</summary>
    public bool IsDummy { get => _isDummy || Type == (_dummyType ??= TrainingDummies.EnemyType); set => _isDummy = value; }
    bool _isDummy; static string? _dummyType;
    /// <summary>Placed dummies: the placeable draws the model (it wobbles when struck); this enemy is only the target.</summary>
    public bool DummyBodiless;
    /// <summary>Town dummies: snap onto the block ground once the blocks there are loaded.</summary>
    public bool DummySnap;
    public Node3D? DummyProp;
    public readonly DummyMeter Meter = new();
    float _dNow, _dSnapT, _dLabelT; Label3D? _dLabel; readonly List<Label3D> _dStatus = new();

    /// <summary>BuildShape: the dummy's own model (the env model of data/training.json, scaled to its height), or nothing when the placed prop draws it.</summary>
    bool BuildDummyBody()
    {
        if (DummyBodiless) return true;
        var p = Kit.Get(TrainingDummies.Model);
        if (p == null)
        {   // no model: a post and a straw body
            var wood = Mat(new Color(.55f, .4f, .25f)); var straw = Mat(new Color(.85f, .72f, .42f));
            Add(new CylinderMesh { TopRadius = .06f, BottomRadius = .07f, Height = 1.8f, RadialSegments = 8 }, wood, new Vector3(0, .9f, 0));
            Add(new CapsuleMesh { Radius = .26f, Height = .9f, RadialSegments = 10, Rings = 3 }, straw, new Vector3(0, 1.25f, 0));
            Add(new SphereMesh { Radius = .18f, Height = .36f, RadialSegments = 10, Rings = 5 }, straw, new Vector3(0, 1.85f, 0));
            return true;
        }
        float k = p.Box.Size.Y > .01f ? TrainingDummies.Height / p.Box.Size.Y : 1f;
        var xf = new Transform3D(Basis.Identity.Scaled(Vector3.One * k), new Vector3(0, -p.Box.Position.Y * k, 0)) * p.Xf;
        var mi = new MeshInstance3D { Mesh = p.Mesh, Transform = xf };
        for (int s = 0; s < p.Mesh.GetSurfaceCount(); s++)
            if ((mi.GetActiveMaterial(s) ?? p.Mesh.SurfaceGetMaterial(s)) is StandardMaterial3D m0)
            { var m = (StandardMaterial3D)m0.Duplicate(); mi.SetSurfaceOverrideMaterial(s, m); _mats.Add(m); _baseCols.Add(m.AlbedoColor); }
        _body.AddChild(mi);
        return true;
    }

    /// <summary>TakeHit for a dummy: the full damage sum (resists, the hero's bonuses), statuses, numbers, a jolt; health refills instead of dying.</summary>
    void DummyHit(HitInfo h)
    {
        if (h.IsPlayer && !h.Remote) Targeting.NoteHostile(this);
        if (h.IsPlayer && !h.Remote && h.Attacker is not Pet) Titles.OnHeroHit(this, h);
        float dealt = Incoming(h); int dmg = Mathf.Max(1, Mathf.RoundToInt(dealt));
        Hp -= dmg; if (Hp < 1) Hp = MaxHp; _flash = .12f;
        Meter.Add(_dNow, dmg, h.Type, h.Crit, false); _dLabelT = 0;
        if (h.IsPlayer && h.Attacker is not Pet) { var D = Game.D; var p = Player.Instance; if (p != null) { p.Hp = Mathf.Min(D.MaxHp(), p.Hp + dmg * (Game.TS["leech"] + h.Leech) / 100f * Player.HealIn); p.Mp = Mathf.Min(D.MaxMp(), p.Mp + dmg * Game.TS["mleech"] / 100f); } }
        ApplyStatuses(h, dealt);
        if (!h.NoText) FloatText.Spawn(this, GlobalPosition + new Vector3(0, HeightM() + 0.3f, 0), h.Crit ? dmg + "!" : dmg.ToString(), h.Crit ? new Color(1, 0.82f, 0.3f) : h.Type != "physical" ? Dmg.TypeColor(h.Type) : h.Fire ? new Color(1, 0.7f, 0.4f) : Colors.White, h.Crit ? 1.25f : 1f);
        Fx.Burst(GlobalPosition + new Vector3(0, HeightM() * 0.6f, 0), h.Crit ? new Color(1, 0.8f, 0.2f) : new Color(1f, .85f, .5f), h.Crit ? 10 : 5, 3f, 0.3f, 0.07f);
        var away = GlobalPosition - h.From; away.Y = 0; Feel.Load();
        if (away.LengthSquared() > 0.001f) _recoilDir = Basis.Inverse() * away.Normalized();
        _recoilK = Mathf.Clamp(h.Knock / 5f, 0.4f, 1.2f) * (h.Crit ? 1.3f : 1f); _recoilT = Feel.RecoilTime;
        if (h.IsPlayer && h.Attacker is Player && h.Kind is not ("light" or "combo" or "power")) Feel.HitStop(Feel.ForHit(h, false));
        if (away.LengthSquared() > 0.001f) Flinch(dmg);
        if (DummyProp is PlacedNode pn && IsInstanceValid(pn)) pn.Wobble();
    }

    /// <summary>_PhysicsProcess for a dummy: stays put and idle, statuses tick (their damage counts), the meter resets after a pause.</summary>
    void DummyTick(float dt)
    {
        _dNow += dt;
        if (DummyProp != null && !IsInstanceValid(DummyProp)) { QueueFree(); return; }
        if (_state == State.Dead) { _state = State.Idle; _body.Visible = true; _label.Visible = true; CollisionLayer = 2; }
        _state = State.Idle; _stun = 0; _kb = Vector3.Zero; _launch = 0; Velocity = Vector3.Zero;
        if (DummySnap) DummySnapTick(dt);
        if (GlobalPosition.DistanceSquaredTo(_home) > 1e-4f) { GlobalPosition = _home; ResetPhysicsInterpolation(); }   // pulls, knock-ups and shoves do not move it
        Level = Math.Max(1, Game.D.Level);
        var me = Player.Instance; float distP = me == null ? 999f : (me.GlobalPosition - GlobalPosition).Length();
        PlateTick(dt, distP);
        // the jolt, flinch, flash and status tint (as Enemy._PhysicsProcess)
        if (_recoilT > 0 || _body.Position != Vector3.Zero)
        {
            _recoilT = Mathf.Max(0, _recoilT - dt); float f = _recoilT / Mathf.Max(0.01f, Feel.RecoilTime); f *= f;
            float k = f * _recoilK; _body.Position = _recoilDir * Feel.RecoilPush * k;
            _body.Scale = new Vector3(1 + Feel.RecoilSquash * k * 0.5f, 1 - Feel.RecoilSquash * k, 1 + Feel.RecoilSquash * k * 0.5f);
        }
        FlinchTick(dt);
        if (_killT > 0) { _killT -= dt; if (_killT <= 0) KillFlash(false); }
        if (_flash > 0) { _flash -= dt; foreach (var m in _mats) m.AlbedoColor = Colors.White; }
        else { var st = Status.Tint; for (int i = 0; i < _mats.Count; i++) _mats[i].AlbedoColor = _baseCols[i].Lerp(new Color(st.R, st.G, st.B), st.A); }
        // damage over time: counted by the meter, never kills
        Status.Tick(dt, (type, amount, col) =>
        {
            float d = type == "true" ? amount : amount * (1 - Mathf.Clamp(ResPct(type), -100, 90) / 100f) * Status.TakenMul;
            int n = Mathf.Max(1, Mathf.RoundToInt(d)); Hp -= n; Meter.Add(_dNow, n, type, false, true);
            FloatText.Spawn(this, GlobalPosition + new Vector3(GD.Randf() - .5f, HeightM() + 0.1f, 0), n.ToString(), col, 0.7f);
        });
        if (Hp < 1) Hp = MaxHp;
        if (Meter.Live && _dNow - Meter.Last > TrainingDummies.ResetAfter) { Meter.Reset(); Hp = MaxHp; _barRatio = -1; _dLabelT = 0; }
        _dLabelT -= dt; if (_dLabelT <= 0) { _dLabelT = .1f; DummyPanel(distP); }
    }

    /// <summary>Town dummies: stand on the highest block floor with headroom near where they were put (once its blocks are loaded).</summary>
    void DummySnapTick(float dt)
    {
        _dSnapT -= dt; if (_dSnapT > 0) return; _dSnapT = .5f;
        var a = BlockWorld.I?.Area; float x = _home.X, z = _home.Z;
        if (!BlockWorld.Enabled) { DummySnap = false; return; }   // no block world: the smooth ground it was put on
        if (a == null || a.Key != "overworld") return;
        if (!BlockWorld.Drawn(x, z)) return;
        int bx = Blocks.Cell(x), bz = Blocks.Cell(z), top = Blocks.Cell(_home.Y + 4f), bottom = Blocks.Cell(_home.Y - 6f), air = 0, need = Mathf.CeilToInt(2f * Blocks.Inv);
        for (int y = top; y >= bottom; y--)
        {
            byte b = a.Get(bx, y, bz); if (b == 255) return;   // not loaded yet: try again
            var d = Blocks.Def(b);
            if (b != 0 && d.Solid && !d.IsFluid) { if (air >= need) { _home = new Vector3(x, (y + 1) * Blocks.Size, z); GlobalPosition = _home; ResetPhysicsInterpolation(); DummySnap = false; return; } air = 0; }
            else air++;
        }
        DummySnap = false;   // no block floor here: the smooth ground it was put on
    }

    /// <summary>The floating meter (DPS, total, biggest, time, split) and the statuses on it (name, stacks, seconds left), each in its colour.</summary>
    void DummyPanel(float distP)
    {
        bool show = distP < TrainingDummies.ShowRange || Targeting.Aim == this;
        float y0 = HeightM() + .75f;
        if (_dLabel == null || !IsInstanceValid(_dLabel))
        {
            _dLabel = new Label3D { FontSize = 24, OutlineSize = 7, PixelSize = .0045f, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = false, OutlineModulate = new Color(.05f, .04f, .03f, .95f),
                VerticalAlignment = VerticalAlignment.Bottom, Position = new Vector3(0, y0, 0), Modulate = new Color(1f, .9f, .55f) };
            AddChild(_dLabel);
        }
        _dLabel.Visible = show;
        int lines = 1;
        if (show)
        {
            var sb = new StringBuilder(); float now = _dNow;
            if (Meter.Live)
            {
                sb.Append($"DPS {Meter.Dps(now):N0}   (avg {Meter.Avg:N0})\n");
                sb.Append($"Total {Meter.Total:N0}   Biggest {Meter.Biggest:N0}{(Meter.BigCrit ? "!" : "")}\n");
                sb.Append($"{now - Meter.Start:0.0} s   {Meter.Hits} hits");
                string split = Meter.Split(); if (split != "") sb.Append('\n').Append(split);
                _dLabel.Modulate = new Color(1f, .9f, .55f);
            }
            else
            {
                sb.Append("Strike me: DPS meter");
                if (Meter.Summary != "") sb.Append('\n').Append(Meter.Summary);
                _dLabel.Modulate = new Color(.85f, .82f, .75f, .85f);
            }
            sb.Append("\n(your damage only)");   // the meter is local: in multiplayer each player sees only their own hits on it
            string txt = sb.ToString(); lines = txt.Split('\n').Length;
            if (_dLabel.Text != txt) _dLabel.Text = txt;
        }
        // statuses: one line each above the meter, in the status colour
        var list = show ? Status.List : new List<StatusInst>();
        float lineH = 24 * 1.25f * .0045f, sy = y0 + lines * lineH + .06f;
        for (int i = 0; i < Math.Max(list.Count, _dStatus.Count); i++)
        {
            if (i >= list.Count) { _dStatus[i].Visible = false; continue; }
            if (i >= _dStatus.Count)
            {
                var l = new Label3D { FontSize = 22, OutlineSize = 6, PixelSize = .0045f, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = false, OutlineModulate = new Color(.05f, .04f, .03f, .95f), VerticalAlignment = VerticalAlignment.Bottom };
                AddChild(l); _dStatus.Add(l);
            }
            var s = list[i]; var lb = _dStatus[i];
            lb.Visible = true; lb.Position = new Vector3(0, sy + i * lineH * .95f, 0); lb.Modulate = s.Def.Col.Lightened(.25f);
            lb.Text = $"{s.Def.Name}{(s.Stacks > 1 ? " x" + s.Stacks : "")}  {s.T:0.0} s";
        }
    }

    /// <summary>The target bar's line for a dummy (Hud).</summary>
    public string DummyHudLine => Meter.Live ? $"DPS {Meter.Dps(_dNow):N0}   total {Meter.Total:N0}   biggest {Meter.Biggest:N0}   {_dNow - Meter.Start:0.0} s   (your damage only)" : Meter.Summary != "" ? Meter.Summary + "   (your damage only)" : "Training dummy: strike it to measure your damage (your damage only)";
}
