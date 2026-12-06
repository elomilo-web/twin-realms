using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The longer you play in one sitting, the harder the overworld pushes back (data/progression.json "threat"):
/// one threat level every few minutes makes overworld monsters tougher and respawn sooner, and ambush packs appear around you
/// and hunt you. Ambushes are rare (several minutes apart, never right after the last one, a login or a teleport) but big:
/// the pack grows with threat, the hero's level / the area's danger and the heroes nearby, a big pack has a leader, and it
/// arrives in waves from out of sight. In multiplayer the host runs them for everyone. Ticked from Main.
/// </summary>
public static class Threat
{
    static bool _loaded; static float _minPer = 8, _hpP = 8, _dmgP = 5, _resP = 7, _int = 300, _intPer = 10, _intMin = 200, _jitter = .3f, _dist = 45, _safe = 70;
    static float _first = 240, _afterTp = 120, _afterClear = 90, _retry = 30, _tpJump = 30;
    static float _packPerThreat = .4f, _packLvPerMob = 10, _packPerHero = 2, _packRandom = 1, _viewCone = 70, _waveMin = 2, _waveMax = 4, _despawn = 70;
    static int _max = 10, _packBase = 2, _packMax = 10, _leaderFrom = 5, _waveSize = 3, _aliveBase = 6, _alivePer = 4;
    static string _leaderPrefix = "Warband";
    // 2026-12-05 the owner: "ambushes are still too often; clean up the ambush mobs after a while". A roll when the timer runs out (chance),
    // no ambush during or soon after a fight, while building or mining, or in a town; ambushers melt away after despawnIdle s without
    // a blow either way, or once every hero is despawnFar m off (after despawnGrace s), with a puff, on every machine (Net.AmbushGone).
    static float _chance = .45f, _chanceSkip = .5f, _afterFight = 120, _afterBuild = 180, _townMargin = 40, _despawnIdle = 90, _despawnFar = 50, _despawnGrace = 12, _fightNear = 6;
    sealed class Watch { public float Age, Idle, Hp = -1; }
    static readonly Dictionary<Enemy, Watch> _watch = new();
    static readonly Dictionary<int, string[]> _pools = new();
    static float _t, _spawnT = 240f; static int _shown;
    static readonly List<Enemy> _live = new();
    static readonly List<(Enemy e, float delay, long peer)> _pending = new();   // later waves, not in the tree yet
    static bool _hadLive; static Vector3 _lastPos; static bool _hasLast;

    public static int Level { get { Load(); return Math.Min(_max, (int)(_t / 60f / Math.Max(.1f, _minPer))); } }
    public static float HpP { get { Load(); return _hpP; } }
    public static float DmgP { get { Load(); return _dmgP; } }
    public static float RespawnMul => Mathf.Max(.3f, 1f - Level * _resP / 100f);
    public static float Minutes => _t / 60f;

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        var r = JsonUtil.Load("res://data/progression.json").RootElement; if (!r.TryGetProperty("threat", out var t)) return;
        _minPer = JsonUtil.F(t, "minutesPerLevel", _minPer); _max = (int)JsonUtil.F(t, "max", _max); _hpP = JsonUtil.F(t, "hpP", _hpP); _dmgP = JsonUtil.F(t, "dmgP", _dmgP); _resP = JsonUtil.F(t, "respawnP", _resP);
        _int = JsonUtil.F(t, "interval", _int); _intPer = JsonUtil.F(t, "intervalPerLevel", _intPer); _intMin = JsonUtil.F(t, "minInterval", _intMin); _jitter = JsonUtil.F(t, "intervalJitter", _jitter);
        _first = JsonUtil.F(t, "firstDelay", _first); _afterTp = JsonUtil.F(t, "afterTeleport", _afterTp); _afterClear = JsonUtil.F(t, "afterClear", _afterClear); _retry = JsonUtil.F(t, "retry", _retry); _tpJump = JsonUtil.F(t, "teleportJump", _tpJump);
        _packBase = (int)JsonUtil.F(t, "packBase", _packBase); _packPerThreat = JsonUtil.F(t, "packPerThreat", _packPerThreat); _packLvPerMob = JsonUtil.F(t, "packLevelsPerMob", _packLvPerMob);
        _packPerHero = JsonUtil.F(t, "packPerHero", _packPerHero); _packRandom = JsonUtil.F(t, "packRandom", _packRandom); _packMax = (int)JsonUtil.F(t, "packMax", _packMax);
        _leaderFrom = (int)JsonUtil.F(t, "leaderFrom", _leaderFrom); _leaderPrefix = JsonUtil.S(t, "leaderPrefix", _leaderPrefix);
        _waveSize = Math.Max(1, (int)JsonUtil.F(t, "waveSize", _waveSize)); _waveMin = JsonUtil.F(t, "waveDelayMin", _waveMin); _waveMax = Mathf.Max(_waveMin, JsonUtil.F(t, "waveDelayMax", _waveMax));
        _viewCone = JsonUtil.F(t, "viewCone", _viewCone); _despawn = JsonUtil.F(t, "despawnDist", _despawn);
        _aliveBase = (int)JsonUtil.F(t, "aliveBase", _aliveBase); _alivePer = (int)JsonUtil.F(t, "alivePerLevel", _alivePer);
        _dist = JsonUtil.F(t, "ambushDist", _dist); _safe = JsonUtil.F(t, "safeRadius", _safe);
        _chance = JsonUtil.F(t, "chance", _chance); _chanceSkip = JsonUtil.F(t, "chanceSkip", _chanceSkip); _afterFight = JsonUtil.F(t, "afterFight", _afterFight); _afterBuild = JsonUtil.F(t, "afterBuild", _afterBuild);
        _townMargin = JsonUtil.F(t, "townMargin", _townMargin); _despawnIdle = JsonUtil.F(t, "despawnIdle", _despawnIdle); _despawnFar = JsonUtil.F(t, "despawnFar", _despawn); _despawnGrace = JsonUtil.F(t, "despawnGrace", _despawnGrace); _fightNear = JsonUtil.F(t, "fightNear", _fightNear);
        _sleepLv = (int)JsonUtil.F(t, "sleepLevel", _sleepLv); _morning = JsonUtil.F(t, "sleepMorningHour", _morning); _nightFrom = JsonUtil.F(t, "sleepNightFrom", _nightFrom); _sleepHeal = JsonUtil.F(t, "sleepHeal", _sleepHeal);
        if (t.TryGetProperty("pools", out var p)) foreach (var o in p.EnumerateObject()) { var l = new List<string>(); foreach (var x in o.Value.EnumerateArray()) l.Add(x.GetString() ?? "wolf"); _pools[int.Parse(o.Name)] = l.ToArray(); }
    }

    /// <summary>Seconds to the next ambush at this threat level: interval - intervalPerLevel x threat (at least minInterval), +- intervalJitter.</summary>
    static float Interval(int lv) => Mathf.Max(_intMin, _int - _intPer * lv) * (1f + (GD.Randf() * 2f - 1f) * Mathf.Clamp(_jitter, 0, .9f));

    /// <summary>A new session (scene start): calm again, and the first ambush at least firstDelay away.</summary>
    public static void Reset()
    {
        Load(); _t = 0; _spawnT = _first; _shown = 0; _live.Clear(); _watch.Clear(); _hadLive = false; _hasLast = false;
        foreach (var (e, _, _) in _pending) if (GodotObject.IsInstanceValid(e) && !e.IsInsideTree()) e.Free();
        _pending.Clear();
    }

    static int _sleepLv = 1; static float _morning = 7, _nightFrom = 19, _sleepHeal = 1;
    /// <summary>Slept in the home bed (HomeBed, data/progression.json threat.sleep*): threat back to sleepLevel, the next ambush a full
    /// interval away, the clock on to morning if it is night. In multiplayer only the host's sleep counts (the host runs the ambushes).</summary>
    public static void Sleep()
    {
        Load(); var p = Player.Instance;
        if (Net.IsClient) { Ui.Note("You rest a while (only the host's sleep quiets the roads)", new Color(.8f, .85f, 1f)); return; }
        int lv = Mathf.Clamp(_sleepLv, 0, _max);
        _t = Mathf.Min(_t, lv * 60f * Mathf.Max(.1f, _minPer)); _shown = Level;
        _spawnT = Interval(Level);
        float h = World.TimeOfDay * 24f; bool night = _nightFrom > _morning ? h >= _nightFrom || h < _morning : h >= _nightFrom && h < _morning;
        if (night) World.TimeOfDay = Mathf.PosMod(_morning / 24f, 1f);   // a host sends the clock to everyone every 2 s
        if (_sleepHeal > 0 && p != null && !p.Dead) { p.Hp = Game.D.MaxHp(); p.Mp = Game.D.MaxMp(); p.St = Game.D.MaxSt(); }
        Ui.Flash(new Color(0f, 0f, .05f, .9f)); Sfx.Play("click");
        Ui.Note(night ? "You sleep until morning. You feel rested: the roads seem quieter" : "You feel rested: the roads seem quieter", new Color(.75f, .9f, 1f));
    }

    /// <summary>Test hook (MpBot): skip the wait and spawn an ambush now (threat counted as at least 1).</summary>
    public static bool ForceNext;
    /// <summary>Test hook (MpBot): an ambush on this spot now, announced to this player.</summary>
    public static void SpawnFor(Vector3 at, long peer) { Load(); if (World.I != null) Ambush(Mathf.Max(1, Level), at, peer); }

    public static void Tick(float dt)
    {
        Load(); var p = Player.Instance; if (p == null || World.I == null) return;
        // multiplayer: the host runs the ambushes for everyone (they are shared monsters); friends only see them
        if (Net.IsClient) return;
        bool hosting = Net.IsHost && Net.I!.Players.Count > 1;
        // a teleport, a respawn or a trip through a dungeon moved us far in one step: no ambush right on arrival
        if (_hasLast && p.GlobalPosition.DistanceTo(_lastPos) > _tpJump) _spawnT = Mathf.Max(_spawnT, _afterTp);
        _lastPos = p.GlobalPosition; _hasLast = true;
        if (!hosting && (Dungeon.Active || Arenas.Active || p.Dead)) return;   // only time out in the world counts
        _t += dt;
        int lv = Level;
        if (lv > _shown) { _shown = lv; Ui.Note($"The land grows restless (threat {lv}): monsters are stronger and roam in greater numbers", new Color(1f, .55f, .4f)); }
        _live.RemoveAll(e => { bool gone = !GodotObject.IsInstanceValid(e) || e.Dead; if (gone) _watch.Remove(e); return gone; });
        foreach (var k in World.NetExtra.Where(kv => !GodotObject.IsInstanceValid(kv.Value)).Select(kv => kv.Key).ToList()) World.NetExtra.Remove(k);   // gone ambushers
        WaveTick(dt);
        // clean-up: an ambusher melts away after despawnIdle s with no blow landed on it and no hero in reach, or once every hero is
        // despawnFar m off (after despawnGrace s on the field); a puff of smoke, and gone on every machine
        for (int i = _live.Count - 1; i >= 0; i--)
        {
            var e = _live[i]; if (!e.IsInsideTree()) continue;
            if (!_watch.TryGetValue(e, out var w)) _watch[e] = w = new Watch();
            float near = NearestHero(e.GlobalPosition); w.Age += dt;
            bool fighting = (w.Hp >= 0 && e.Hp < w.Hp - .01f) || (e.Hunting && near < _fightNear);
            w.Hp = e.Hp; w.Idle = fighting ? 0 : w.Idle + dt;
            if ((w.Age > _despawnGrace && near > _despawnFar) || w.Idle > _despawnIdle) { Vanish(e); _live.RemoveAt(i); _watch.Remove(e); }
        }
        // the last pack is gone: a breather before the next one
        bool busy = _live.Count + _pending.Count > 0;
        if (_hadLive && !busy) _spawnT = Mathf.Max(_spawnT, _afterClear);
        _hadLive = busy;
        // never right after a fight, or while building or mining: the clock is held back
        if (p.InCombat) _spawnT = Mathf.Max(_spawnT, _afterFight);
        if (Player.BuildMode) _spawnT = Mathf.Max(_spawnT, _afterBuild);
        _spawnT -= dt; if (_spawnT > 0 && !ForceNext) return;
        bool force = ForceNext; ForceNext = false; if (force) lv = Mathf.Max(1, lv);
        if (!force && (lv <= 0 || Bot.Wanted() || Observer.Wanted() || Shots.Wanted() || MpBot.Wanted() != null)) { _spawnT = Interval(lv); return; }   // the test bots need a calm world
        // the timer ran out: only a chance of an ambush; otherwise wait part of another interval
        if (!force && GD.Randf() > _chance * SpawnRules.Rate(true)) { _spawnT = Interval(lv) * Mathf.Clamp(_chanceSkip, .1f, 1f); return; }   // half as often by day (data/spawning.json)
        // who gets ambushed: any hero out in the world, away from Oakhaven (ours, or in a hosted world any player's)
        var spots = new List<(Vector3 at, long peer)>();
        if (hosting) { foreach (var h in Net.WorldHeroes()) spots.Add((h.GlobalPosition, h is RemoteHero rh ? rh.Peer : Net.MyId)); }
        else if (!p.Dead) spots.Add((p.GlobalPosition, Net.MyId));
        spots.RemoveAll(s => !force && (new Vector2(s.at.X, s.at.Z).Length() < _safe || InTown(s.at) || Fighting(s.at)));   // Oakhaven, towns and heroes in a fight stay safe
        // one pack at a time (alone), or under the alive cap (hosting): otherwise try again shortly
        if (!force && (spots.Count == 0 || (spots.Count <= 1 && busy) || _live.Count + _pending.Count >= (_aliveBase + _alivePer * lv) * Mathf.Max(1, spots.Count))) { _spawnT = _retry; return; }
        if (spots.Count == 0) { _spawnT = _retry; return; }
        _spawnT = Interval(lv);
        var (at, peer) = spots[(int)(GD.Randi() % (uint)spots.Count)];
        Ambush(lv, at, peer);
    }

    /// <summary>In or near a settlement (data/lands places of kind city, village, castle or stilts, plus townMargin m): no ambush there.</summary>
    static bool InTown(Vector3 at)
    {
        foreach (var L in Lands.All) foreach (var pl in L.Places)
            if (pl.Kind is "city" or "village" or "castle" or "stilts" && new Vector2(at.X - pl.X, at.Z - pl.Z).Length() < pl.R + _townMargin) return true;
        return false;
    }
    /// <summary>A monster is hunting someone within 25 m of this spot (a friend's fight, seen from the host).</summary>
    static bool Fighting(Vector3 at)
    {
        if (World.I == null) return false;
        foreach (var n in Enemy.All) if (n is Enemy e && !e.Dead && e.Hunting && !e.Ambusher && e.GlobalPosition.DistanceSquaredTo(at) < 625f) return true;
        return false;
    }

    /// <summary>The clean-up: a puff of smoke, the body shrinks away, and (hosting) every friend's copy goes too.</summary>
    static void Vanish(Enemy e)
    {
        if (Net.IsHost && e.NetIdx >= 0) { World.NetExtra.Remove(e.NetIdx); Net.I!.AmbushGone(e.NetIdx); }
        Fade(e);
    }
    /// <summary>Smoke puff and a quick shrink, then freed (also used for a friend's copy, NetAmbush.cs).</summary>
    public static void Fade(Enemy e)
    {
        if (!GodotObject.IsInstanceValid(e)) return;
        if (!e.IsInsideTree()) { e.QueueFree(); return; }
        var at = e.GlobalPosition; float h = e.HeightM();
        Fx.Dust(at, 1.3f, .7f); Fx.Burst(at + Vector3.Up * h * .5f, new Color(.6f, .6f, .66f), 18, 2.4f, .8f, .22f, 1.5f);
        e.ProcessMode = Node.ProcessModeEnum.Disabled; e.CollisionLayer = 0;
        foreach (var c in e.GetChildren()) if (c is Label3D l) l.Visible = false;
        var body = e.GetNodeOrNull<Node3D>("Body");
        var tw = e.GetTree().CreateTween();
        if (body != null) tw.TweenProperty(body, "scale", Vector3.One * .05f, .4f).SetEase(Tween.EaseType.In);
        else tw.TweenInterval(.4f);
        tw.TweenCallback(Callable.From(() => { if (GodotObject.IsInstanceValid(e)) e.QueueFree(); }));
    }

    static float NearestHero(Vector3 at)
    {
        float best = 1e9f; var p = Player.Instance;
        if (p != null && !p.Dead) best = p.GlobalPosition.DistanceTo(at);
        if (Net.IsHost) foreach (var h in Net.WorldHeroes()) best = Mathf.Min(best, h.GlobalPosition.DistanceTo(at));
        return best;
    }

    /// <summary>Pack size: packBase + threat x packPerThreat + level / packLevelsPerMob + packPerHero per extra hero within 40 m,
    /// plus 0..packRandom, at most packMax (2-3 at low level and threat, 6-10 late or in a party).</summary>
    static int PackSize(int threat, int lvl, Vector3 at)
    {
        int heroes = 1;
        if (Net.IsHost) heroes = Mathf.Max(1, Net.WorldHeroes().Count(h => h.GlobalPosition.DistanceTo(at) < 40f));
        float n = _packBase + threat * _packPerThreat + lvl / Mathf.Max(1f, _packLvPerMob) + (heroes - 1) * _packPerHero + GD.Randf() * (_packRandom + .999f);
        return Mathf.Clamp((int)n, 1, Mathf.Max(1, _packMax));
    }

    /// <summary>Where the pack comes from: ambushDist away, outside the camera's view (viewCone degrees either side of where it looks),
    /// turned back from the island's edge.</summary>
    static Vector3 Origin(Vector3 at, long peer)
    {
        Vector3 fwd = Vector3.Zero;
        if (peer == Net.MyId && Player.Instance?.GetViewport()?.GetCamera3D() is { } cam) { fwd = -cam.GlobalBasis.Z; fwd.Y = 0; if (fwd.LengthSquared() > .001f) fwd = fwd.Normalized(); }
        Vector3 c = at;
        for (int k = 0; k < 10; k++)
        {
            float a0 = GD.Randf() * Mathf.Tau; var dir = new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0));
            c = at + dir * _dist;
            if (Mathf.Abs(c.X) > World.Half - 20 || Mathf.Abs(c.Z) > World.Half - 20) continue;
            if (fwd != Vector3.Zero && Mathf.RadToDeg(fwd.AngleTo(dir)) < _viewCone) continue;
            return c;
        }
        if (Mathf.Abs(c.X) > World.Half - 20 || Mathf.Abs(c.Z) > World.Half - 20) c = at - (c - at);
        return c;
    }

    static void Ambush(int lv, Vector3 at, long peer)
    {
        if (!_pools.TryGetValue(World.Realm, out var pool) || pool.Length == 0) return;
        var c = Origin(at, peer);
        int lvl = Progression.OverworldLevel(Game.LevelAt(c.X, c.Z, World.Realm), false);
        int heroLv = peer == Net.MyId ? Game.D.Level : Net.I != null && Net.I.Players.TryGetValue(peer, out var pi) ? pi.Level : lvl;
        int n = PackSize(lv, Mathf.Max(lvl, heroLv), at);
        bool led = n >= _leaderFrom;
        string? leaderName = null;
        for (int i = 0; i < n; i++)
        {
            float a = i / (float)n * Mathf.Tau, r = 2f + GD.Randf() * 3f;
            var e = new Enemy { Type = pool[(int)(GD.Randi() % (uint)pool.Length)], Level = lvl, Ambusher = true, NoLeash = true, AnyRealm = false, RespawnTime = 0, Position = SpawnRules.Floor(World.OnGround(c.X + Mathf.Cos(a) * r, c.Z + Mathf.Sin(a) * r, .3f)) };   // on the block top
            if (led && i == 0)
            {   // a big pack is led: a few levels up, tougher, worth more (zones.json rules.leader*)
                e.Leader = true; e.Prefix = _leaderPrefix == "" ? "" : _leaderPrefix + " ";
                e.Level = lvl + Zones.LeaderLvlMin + (int)(GD.Randf() * (Zones.LeaderLvlMax - Zones.LeaderLvlMin + 1));
                e.TierHp = Zones.LeaderHp; e.TierDmg = Zones.LeaderDmg; leaderName = e.Type;
            }
            // waves: the first waveSize come at once, each next group waveDelayMin..waveDelayMax s after the one before
            int wave = i / _waveSize;
            if (wave == 0) Place(e);
            else _pending.Add((e, wave * (float)GD.RandRange(_waveMin, _waveMax), peer));
        }
        string msg = led ? $"An ambush! A warband of {n} closes in" : $"An ambush! {n} foes close in";
        if (Net.IsHost) Net.I!.NoteTo(peer, msg); else Ui.Note(msg, new Color(1f, .5f, .35f));
    }

    /// <summary>Puts an ambusher into the world (hosting: a shared monster with its own network number every friend gets a copy of).</summary>
    static void Place(Enemy e)
    {
        if (World.I == null) { e.Free(); return; }
        if (Net.IsHost) World.AddNetExtra(e);
        World.I.Over.AddChild(e); _live.Add(e);
        if (Net.IsHost) Net.I!.AmbushSpawn(e);
    }

    /// <summary>Later waves: when their time comes, they step in from out of sight (moved back out if the hero came close to their spot).</summary>
    static void WaveTick(float dt)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var (e, d, peer) = _pending[i]; d -= dt;
            if (d > 0) { _pending[i] = (e, d, peer); continue; }
            _pending.RemoveAt(i);
            if (!GodotObject.IsInstanceValid(e)) continue;
            var hero = Enemy.HeroOf(peer);
            if (hero != null)
            {
                var off = e.Position - hero.GlobalPosition; off.Y = 0;
                if (off.Length() < _dist * .7f)
                {
                    var dir = off.LengthSquared() > .01f ? off.Normalized() : Vector3.Forward; var at = hero.GlobalPosition + dir * _dist;
                    e.Position = World.OnGround(at.X, at.Z, .3f);
                }
            }
            Place(e);
        }
    }
}
