using System;
using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// The Goblin King (2026-12-06; data/blocks_mining.json "goblinTrader"."king"): killing a goblin trader calls him out of the dark for
/// "life" seconds. He is the trader's size with a gold crown and a gold tint, very fast and hits hard (data/enemies.json goblinKing);
/// each blow that lands on our hero steals gold (floating "-N gold"), and his health comes back faster the more gold he has taken.
/// If time runs out he escapes with it; killed, he drops all of it back and the Goblin Crown (data/uniques.json goblin_crown, once per hero).
/// Also the crown's curse, Gold Gobbler (data/status.json): while worn, each metre walked costs 1 gold. Local to our own game.
/// </summary>
public partial class GoblinKing : Node3D
{
    static float _life = 45, _stealPct = .04f, _stealMin = 5, _stealMax = 250, _regenBase = .004f, _regenPerGold = .0004f, _regenMax = .05f; static int _lvlAdd = 4;
    static bool _loaded; static GoblinKing? _cur;
    Enemy? _foe; float _t; int _stolen; float _regenAcc;

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        var r = CaveGen.Root; if (r.ValueKind != System.Text.Json.JsonValueKind.Object || !r.TryGetProperty("goblinTrader", out var g) || !g.TryGetProperty("king", out var k)) return;
        _life = JsonUtil.F(k, "life", _life); _stealPct = JsonUtil.F(k, "stealPct", _stealPct); _stealMin = JsonUtil.F(k, "stealMin", _stealMin); _stealMax = JsonUtil.F(k, "stealMax", _stealMax);
        _regenBase = JsonUtil.F(k, "regenBase", _regenBase); _regenPerGold = JsonUtil.F(k, "regenPerGold", _regenPerGold); _regenMax = JsonUtil.F(k, "regenMax", _regenMax); _lvlAdd = (int)JsonUtil.F(k, "levelAdd", _lvlAdd);
    }

    /// <summary>The trader died at this spot: the king comes.</summary>
    public static void Summon(Vector3 at)
    {
        Load(); if (World.I is not { } w || !EnemyDb.Has("goblinKing")) return;
        if (_cur != null && IsInstanceValid(_cur)) return;
        int lvl = Math.Max(Math.Max(1, Game.D.Level), Game.LevelAt(at.X, at.Z, 0)) + _lvlAdd;
        var e = new Enemy { Type = "goblinKing", Level = lvl, Ambusher = true, NoLeash = true, AnyRealm = true, RespawnTime = 0, Position = SpawnRules.Floor(at, 2f, 3f) };
        w.Over.AddChild(e);
        var k = new GoblinKing { _foe = e, Name = "GoblinKing" }; w.Over.AddChild(k); _cur = k;
        // the crown: a little gold ring with points, over the head
        var crown = new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .2f, BottomRadius = .17f, Height = .16f, RadialSegments = 8, Rings = 1 }, Position = new Vector3(0, 1.32f, 0),
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(1f, .8f, .2f), Metallic = .9f, Roughness = .25f, EmissionEnabled = true, Emission = new Color(.6f, .4f, .05f) } };
        for (int i = 0; i < 5; i++)
        {
            float a = i / 5f * Mathf.Tau;
            crown.AddChild(new MeshInstance3D { Mesh = new PrismMesh { Size = new Vector3(.08f, .12f, .04f) }, Position = new Vector3(Mathf.Cos(a) * .18f, .13f, Mathf.Sin(a) * .18f), Rotation = new Vector3(0, -a + Mathf.Pi / 2, 0) });
        }
        e.AddChild(crown);
        Fx.Ring(at, 4f, new Color(1f, .8f, .25f), .8f); Sfx.Play("roar", .7f, 1.5f);
        Ui.Banner("The Goblin King", "comes for his gold!");
        Ui.Note($"The Goblin King! Kill him within {_life:0} s or he escapes with whatever gold he steals.", new Color(1f, .8f, .3f));
    }

    /// <summary>Player.TakeHit: a blow from the king steals gold from our hero.</summary>
    public static void HeroHit(Enemy by, Player p)
    {
        if (_cur == null || !IsInstanceValid(_cur) || _cur._foe != by) return;
        var d = Game.D; if (d.Gold <= 0) return;
        int take = Math.Min(d.Gold, Mathf.Clamp(Mathf.RoundToInt(d.Gold * _stealPct), (int)_stealMin, (int)_stealMax));
        if (take <= 0) return;
        d.Gold -= take; _cur._stolen += take;
        FloatText.Spawn(p, p.GlobalPosition + new Vector3(0, 2.3f, 0), $"-{take} gold", new Color(1f, .8f, .2f), 1.1f);
        Sfx.Play("coin", .7f, .7f);
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta; _t += dt;
        if (_foe == null || !IsInstanceValid(_foe)) { Gone(); return; }
        if (_foe.Dead) { Killed(); return; }
        // regen: faster the more gold stolen (a share of max health per second)
        float per = Mathf.Min(_regenMax, _regenBase + _regenPerGold * _stolen);
        if (_foe.Hp < _foe.MaxHp && per > 0) { _regenAcc += _foe.MaxHp * per * dt; if (_regenAcc >= 1f) { float h = Mathf.Floor(_regenAcc); _regenAcc -= h; _foe.Hp = Mathf.Min(_foe.MaxHp, _foe.Hp + h); } }
        if (_t >= _life)
        {
            Fx.Dust(_foe.GlobalPosition, 1.2f); Sfx.Play("coin", .6f, 1.6f);
            Ui.Note(_stolen > 0 ? $"The Goblin King escapes with {_stolen} of your gold!" : "The Goblin King cackles and vanishes into the dark.", new Color(1f, .6f, .4f));
            _foe.QueueFree(); Gone();
        }
    }

    void Killed()
    {
        var at = _foe!.GlobalPosition;
        if (_stolen > 0) { Game.D.Gold += _stolen; if (Player.Instance is { } p) FloatText.Spawn(p, p.GlobalPosition + new Vector3(0, 2.3f, 0), $"+{_stolen} gold", Ui.Gold, 1.4f); Ui.Note($"You take back the {_stolen} gold he stole", Ui.Gold); }
        string got = Uniques.Give("goblin_crown");
        if (got == "") Ui.Note("The Goblin King's crown crumbles to gold dust (you already won it)", Ui.Dim);
        Fx.Ring(at, 4f, new Color(1f, .8f, .25f), .8f); Sfx.Play("coin", .9f, 1.2f); Game.Save();
        Gone();
    }
    void Gone() { if (_cur == this) _cur = null; QueueFree(); }

    // ---------------------------------------------------------------- the crown's curse
    static Vector3 _last; static bool _have; static float _walked, _chk;
    /// <summary>Per frame (SkyLife): while the Goblin Crown is worn every metre walked on the ground costs 1 gold; the curse shows as a status.</summary>
    public static void CrownTick(float dt)
    {
        var p = Player.Instance; if (p == null || p.Dead) { _have = false; return; }
        if ((_chk -= dt) <= 0)
        {
            _chk = .5f;
            var hd = Game.D.Eq.GetValueOrDefault("head");
            bool on = hd != null && hd.Unique && Uniques.Of(hd)?.Id == "goblin_crown";
            if (!on) { _have = false; return; }
            p.Statuses.Add("goldGobbler", 1, 0, 0);   // (renewed while worn: gone 2 s after it comes off)
            if (!_have) { _have = true; _last = p.GlobalPosition; _walked = 0; }
        }
        if (!_have) return;
        var now = p.GlobalPosition; var dv = now - _last; dv.Y = 0; _last = now;
        float m = dv.Length(); if (m > 3f || !p.IsOnFloor()) return;   // teleports and falls are free
        _walked += m;
        while (_walked >= 1f)
        {
            _walked -= 1f;
            if (Game.D.Gold > 0) Game.D.Gold -= 1;
        }
    }
}
