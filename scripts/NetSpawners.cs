using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Monster spawners for every player (2026-12-05). Each game watches the spawners near its own hero in its own loaded blocks
/// (MineSites.Tick) and asks for a wave with the spawner's cell and a few free spots round it. The host, the online server or the single
/// player grants it here (<see cref="MineSites.Wave"/>) after checking: the area is the overworld, the cell is a sane underground cell,
/// the asking hero is (by the position the granting side knows) near it, the spawner is not broken (the host's blocks, the server's block
/// change list, or the broken set), the spawner's own gap since its last wave, the most alive at once per spawner and per player, and a
/// per-player rate. The monsters are shared like ambushes (World.AddNetExtra; every friend gets a copy, R_SpawnerMob).
/// The online server (and a host far from the cell) has no blocks there: the monsters stand on an invisible ledge at the spawner's floor
/// that only monsters touch (layer 13), and fall-outs or monsters left far from every hero melt away.
/// Tunables: data/blocks_mining.json "spawner"."net".
/// </summary>
public partial class Net
{
    /// <summary>Client: ask the host / server for a wave from the spawner at cell (spots = offsets of free cells round it).</summary>
    public void SpawnerAsk(Vector3I cell, List<Vector3I> spots)
    {
        if (!Active || _server || spots.Count == 0) return;
        var flat = new int[Math.Min(spots.Count, 8) * 3];
        for (int i = 0; i < flat.Length / 3; i++) { flat[i * 3] = spots[i].X; flat[i * 3 + 1] = spots[i].Y; flat[i * 3 + 2] = spots[i].Z; }
        RpcId(1, MethodName.R_SpawnerAsk, BlockAudit.Area, cell, flat);
    }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_SpawnerAsk(string area, Vector3I cell, int[] spots)
    {
        if (!_server) return; long peer = Sender;
        if (peer == MyId || !Players.ContainsKey(peer) || (Dedicated && !_acct.ContainsKey(peer))) return;
        if (area != BlockAudit.Area || spots == null || spots.Length % 3 != 0 || spots.Length > 24) return;
        var l = new List<Vector3I>(); for (int i = 0; i < spots.Length; i += 3) l.Add(new Vector3I(spots[i], spots[i + 1], spots[i + 2]));
        MineSites.Wave(peer, cell, l);
    }
    /// <summary>Host / server: a spawner's monster appeared; every friend gets a copy with the same network number.</summary>
    public void SpawnerMob(Enemy e, Vector3 from)
    {
        foreach (var id in Players.Keys) if (id != MyId) RpcId(id, MethodName.R_SpawnerMob, e.NetIdx, e.Type, e.Level, e.GlobalPosition, from);
    }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_SpawnerMob(int idx, string type, int lvl, Vector3 pos, Vector3 from)
    {
        if (_server || World.I == null || World.NetExtra.ContainsKey(idx) || !EnemyDb.Has(type)) return;
        var e = new Enemy { Type = type, Level = lvl, Ambusher = true, NoLeash = true, AnyRealm = true, Puppet = true, NetIdx = idx, RespawnTime = 0, Position = pos };
        World.NetExtra[idx] = e; World.I.Over.AddChild(e); Count("spawnerMobs");
        if (Player.Instance is { } p && p.GlobalPosition.DistanceTo(from) < 40f) MineSites.Puffs(from, pos);
    }
}

public static partial class MineSites
{
    // ---------------------------------------------------------------- data ("spawner"."net")
    static bool _netRead;
    static float _slack = 8f, _gap = .8f, _peerEvery = 1.5f, _peerBurst = 6f, _despawn = 60f, _ledge = 30f, _forget = 60f;
    static int _peerMax = 12, _maxY = -8;
    static void NetRead()
    {
        if (_netRead) return; _netRead = true;
        var r = CaveGen.Root; if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("spawner", out var s) || !s.TryGetProperty("net", out var n)) return;
        _slack = JsonUtil.F(n, "slack", _slack); _gap = JsonUtil.F(n, "gap", _gap);
        _peerEvery = Mathf.Max(.05f, JsonUtil.F(n, "peerEvery", _peerEvery)); _peerBurst = Mathf.Max(1f, JsonUtil.F(n, "peerBurst", _peerBurst));
        _peerMax = (int)JsonUtil.F(n, "peerMax", _peerMax); _maxY = (int)JsonUtil.F(n, "maxY", _maxY);
        _despawn = JsonUtil.F(n, "despawn", _despawn); _ledge = Mathf.Max(4f, JsonUtil.F(n, "ledge", _ledge)); _forget = JsonUtil.F(n, "forget", _forget);
    }

    // ---------------------------------------------------------------- the granting side (single player, host, online server)
    const uint Ledge = 1u << 12;   // collision layer 13: only spawner monsters stand on it
    sealed class Gate { public double Next, Last; public readonly List<(Enemy e, long peer)> Mobs = new(); public StaticBody3D? Floor; public float FloorY; }
    static readonly Dictionary<Vector3I, Gate> _gates = new();
    static readonly HashSet<Vector3I> _broken = new();
    static readonly Dictionary<long, (double t, float tokens)> _bucket = new();
    static readonly Dictionary<long, double> _logged = new();
    static SpawnerKeeper? _keeper;
    static double Now => Time.GetTicksMsec() / 1000.0;

    /// <summary>
    /// A wave from the spawner at cell, asked for by peer (Net.MyId: our own hero). Checked here; spots are offsets of free cells the asking
    /// game found round it (only those within 3 across and 1 up or down are used).
    /// </summary>
    public static void Wave(long peer, Vector3I cell, List<Vector3I> spots)
    {
        if (Net.IsClient || World.I == null || !GodotObject.IsInstanceValid(World.I)) return;
        Read(); NetRead();
        double now = Now;
        // the player's rate (a token bucket): extra asks are dropped
        var (bt, tok) = _bucket.TryGetValue(peer, out var b) ? b : (now, _peerBurst);
        tok = Mathf.Min(_peerBurst, tok + (float)(now - bt) / _peerEvery);
        if (tok < 1f) { _bucket[peer] = (now, tok); return; }
        _bucket[peer] = (now, tok - 1f);
        if (Refuse(peer, cell) is { } why) { Log(peer, cell, why); return; }
        if (!_gates.TryGetValue(cell, out var g)) _gates[cell] = g = new Gate();
        Prune(g);
        if (now < g.Next) return;
        int room = _max - g.Mobs.Count, mine = 0;
        foreach (var gg in _gates.Values) foreach (var m in gg.Mobs) if (m.peer == peer) mine++;
        room = Math.Min(room, _peerMax - mine); if (room <= 0) return;
        var ok = new List<Vector3I>();
        foreach (var o in spots) if (Math.Abs(o.X) <= 3 && Math.Abs(o.Z) <= 3 && Math.Abs(o.Y) <= 1 && (o.X != 0 || o.Z != 0) && !ok.Contains(o)) ok.Add(o);
        int n = Math.Min(Math.Min(_waveLo + (int)(GD.Randi() % (uint)Math.Max(1, _waveHi - _waveLo + 1)), room), ok.Count); if (n <= 0) return;
        g.Next = now + _ivLo * _gap; g.Last = now;
        // no blocks here on this machine (the online server, or a host far away): an invisible ledge at the spawner's floor
        bool ledge = !HasBlocks(cell);
        if (ledge) MakeLedge(g, cell); else FreeLedge(g);
        var centre = Blocks.Centre(cell);
        int lvl = LevelFor(cell, centre);
        for (int i = 0; i < n; i++)
        {
            var o = ok[i]; var pos = Blocks.W(cell.X + o.X + .5f, cell.Y + o.Y, cell.Z + o.Z + .5f) + new Vector3(0, .05f, 0);
            if (ledge) pos.Y = Mathf.Max(pos.Y, g.FloorY + .05f);
            var e = new Enemy { Type = TypeFor(cell), Level = lvl, AnyRealm = true, NoLeash = true, Ambusher = true, RespawnTime = 0, Position = pos };
            if (Net.IsHost) World.AddNetExtra(e);
            World.I.Over.AddChild(e);
            if (ledge) e.CollisionMask |= Ledge;
            if (Net.IsHost) Net.I!.SpawnerMob(e, centre);
            Puffs(centre, pos);
            g.Mobs.Add((e, peer));
        }
        if (_keeper == null || !GodotObject.IsInstanceValid(_keeper)) { _keeper = new SpawnerKeeper(); World.I.Over.AddChild(_keeper); }
    }

    /// <summary>Why an ask is refused (null: fine).</summary>
    static string? Refuse(long peer, Vector3I cell)
    {
        if (cell.Y < Blocks.MinY || cell.Y >= Blocks.MaxY || cell.Y > _maxY) return "not a spawner depth";
        if (Mathf.Abs(Blocks.M(cell.X)) > Lands.Extent + 16 || Mathf.Abs(Blocks.M(cell.Z)) > Lands.Extent + 16) return "outside the world";
        byte sp = Blocks.Id("monster_spawner"); if (sp == 0) return "no spawner block";
        if (Net.Dedicated && BlockWorld.ServerCell(BlockAudit.Area, cell.X, cell.Y, cell.Z) is { } k)
        {   // the server's change list: the last change a player made there (none = the generated world); a rollback can put a spawner back
            if (k.id != sp) { _broken.Add(cell); return "broken"; }
            _broken.Remove(cell);
        }
        if (_broken.Contains(cell)) return "broken";
        if (!Net.Dedicated && BlockWorld.I is { } bw && GodotObject.IsInstanceValid(bw))
        {   // the host's own overworld: the block if its chunk is made, else the changes it keeps
            var o = bw.Overworld(); byte id = o.Get(cell.X, cell.Y, cell.Z);
            if (id != 255 && id != sp) { _broken.Add(cell); return "broken"; }
            if (id == 255 && o.Diff.TryGetValue(BlockArea.BKey(cell.X, cell.Y, cell.Z), out ushort v) && (v & 255) != sp) { _broken.Add(cell); return "broken"; }
        }
        // the hero must be near it, by the position this machine knows (our own hero, or a friend's last pose)
        Vector3? at = Net.I != null ? Net.I.PosOf(peer) : peer == Net.MyId && Player.Instance is { } me && Net.MyZone == 0 ? me.GlobalPosition : null;
        if (at is not Vector3 pos) return "hero not in the overworld";
        if (peer == Net.MyId ? Player.Instance is not { Dead: false } : Net.I != null && Net.I.Heroes.TryGetValue(peer, out var h) && h.Dead) return "hero is dead";
        if (pos.DistanceTo(Blocks.Centre(cell)) > _range + _slack) return "hero too far from the spawner";
        return null;
    }
    static void Log(long peer, Vector3I cell, string why)
    {
        if (!Net.Dedicated || why == "broken") return;
        double now = Now; if (_logged.TryGetValue(peer, out var t) && now - t < 30) return; _logged[peer] = now;
        GD.Print($"[spawners] refused a wave for {Net.I?.NameOf(peer)} (peer {peer}) at {cell}: {why}");
    }

    /// <summary>This machine has the blocks round the cell in the scene (with collision): our own overworld chunk, meshed.</summary>
    static bool HasBlocks(Vector3I cell)
    {
        if (Net.Dedicated || BlockWorld.I is not { } bw || !GodotObject.IsInstanceValid(bw) || bw.Area is not { } a || a.Key != BlockAudit.Area) return false;
        return a.Chunks.TryGetValue(a.ChunkKeyOf(cell.X, cell.Z), out var c) && c.State >= 5;
    }
    static void MakeLedge(Gate g, Vector3I cell)
    {
        if (g.Floor != null && GodotObject.IsInstanceValid(g.Floor)) return;
        g.FloorY = Blocks.M(cell.Y);   // the top of the floor the spawner stands on
        var at = Blocks.Centre(cell);
        var body = new StaticBody3D { Name = "SpawnerLedge", CollisionLayer = Ledge, CollisionMask = 0, Position = new Vector3(at.X, g.FloorY - .25f, at.Z) };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(_ledge, .5f, _ledge) } });
        World.I!.Over.AddChild(body); g.Floor = body;
    }
    static void FreeLedge(Gate g) { if (g.Floor != null && GodotObject.IsInstanceValid(g.Floor)) g.Floor.QueueFree(); g.Floor = null; }
    static void Prune(Gate g) => g.Mobs.RemoveAll(m => !GodotObject.IsInstanceValid(m.e) || m.e.Dead);

    /// <summary>Every second on the granting side: dead monsters leave the counts; in multiplayer, monsters that fell off a ledge or that no hero
    /// is near melt away; quiet spawners are forgotten (their ledge goes too).</summary>
    static void Housekeep()
    {
        double now = Now;
        var heroes = Net.Active ? Net.WorldHeroes().Where(GodotObject.IsInstanceValid).Select(h => h.GlobalPosition).ToList() : null;
        foreach (var (cell, g) in _gates.ToList())
        {
            Prune(g);
            bool ledge = g.Floor != null && GodotObject.IsInstanceValid(g.Floor);
            if (ledge && HasBlocks(cell)) { FreeLedge(g); ledge = false; }   // the host came here: its own blocks hold them now
            if (heroes != null)
                for (int i = g.Mobs.Count - 1; i >= 0; i--)
                {
                    var e = g.Mobs[i].e; if (!e.IsInsideTree()) continue;
                    var p = e.GlobalPosition;
                    bool fell = ledge && p.Y < g.FloorY - 6f;
                    bool alone = !heroes.Any(h => h.DistanceTo(p) < _despawn);
                    if (!fell && !alone) continue;
                    if (Net.IsHost) World.NetExtra.Remove(e.NetIdx);
                    e.QueueFree(); g.Mobs.RemoveAt(i);
                }
            if (g.Mobs.Count == 0 && now - g.Last > _forget) { FreeLedge(g); _gates.Remove(cell); }
        }
        if (Net.I != null) foreach (var k in _bucket.Keys.ToList()) if (k != Net.MyId && !Net.I.Players.ContainsKey(k)) { _bucket.Remove(k); _logged.Remove(k); }
    }
    static string GateReport() => $"{_gates.Count} spawners granting, {_gates.Values.Sum(g => g.Mobs.Count)} of their monsters alive, {_gates.Values.Count(g => g.Floor != null)} ledges, {_broken.Count} known broken";

    internal static void KeeperTick() { if (!Net.IsClient) Housekeep(); }
}

/// <summary>Runs MineSites' spawner housekeeping once a second on the granting side (a child of the overworld; made with the first wave).</summary>
public sealed partial class SpawnerKeeper : Node
{
    float _t;
    public override void _Process(double delta)
    {
        _t -= (float)delta; if (_t > 0) return; _t = 1f;
        MineSites.KeeperTick();
    }
}
