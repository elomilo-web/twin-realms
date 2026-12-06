using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Dungeon floors with depth (2026-12-05 the owner: "more depth and dimension to dungeons"; data/dungeons.json "layout").
/// The plan: main rooms as rectangles, L shapes, crosses and circles, chained by corridors (some two cells wide), loop corridors
/// between nearby rooms, side rooms, sometimes a secret room behind a mossy wall to dig through, and dead-end treasure alcoves.
/// On block floors (not raid lairs) rooms sit on different levels: corridors become stairs (heights solved over the corridor cells,
/// drawn as one-block steps), rooms get stepped vaults, and a room may hold a feature: a raised ledge (balcony) along one wall with a
/// stair at its end, overlooking the room; a pit with steps down; a chasm across the room with a railed bridge (water or lava below,
/// a stair out at one end); a raised dais; or a water channel. Statues, rubble and rails are blocks; chains, hanging braziers and
/// coloured room light come in <see cref="DressDepth"/>. Each floor is checked: every room can be reached from the entry and back
/// (tile steps up of at most one metre, drops allowed); if not, the features and then the levels are dropped.
/// Everything comes from the floor's seed, so every machine builds the same floor.
/// </summary>
public static partial class Dungeon
{
    const byte KPlain = 0, KCorr = 1, KDais = 2, KLedge = 3, KStair = 4, KPit = 5, KChasm = 6, KSecret = 7, KShaft = 8;
    /// <summary>This floor has levels and features (a block floor that is not a raid lair).</summary>
    static bool _shaped;
    // per tile: floor height (blocks above y 0), kind, room (-1 = corridor or alcove), lowest and highest place to stand, any water or lava
    static int[] _tH = Array.Empty<int>(), _tRoom = Array.Empty<int>(), _tLo = Array.Empty<int>(), _tHi = Array.Empty<int>();
    static byte[] _tK = Array.Empty<byte>(); static bool[] _tWet = Array.Empty<bool>(), _keepT = Array.Empty<bool>(), _lavaT = Array.Empty<bool>();
    // per block column (local to the floor): first air row over the floor, the ceiling row, a bridge deck row (-999 none), fluid kind and depth
    static int _tb = 8, _bw, _bd;
    static short[] _cF = Array.Empty<short>(), _cC = Array.Empty<short>(), _cDeck = Array.Empty<short>();
    static byte[] _cFl = Array.Empty<byte>(), _cFd = Array.Empty<byte>();
    static readonly Dictionary<int, List<(short y, byte id)>> _extra = new();
    static readonly Dictionary<int, int[]> _ways = new();
    static readonly (int dx, int dz)[] Dirs = { (1, 0), (-1, 0), (0, 1), (0, -1) };

    // ---------------------------------------------------------------- data
    static JsonElement LayJ => _doc != null && _doc.RootElement.TryGetProperty("layout", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
    static float LF(string k, float d) { var l = LayJ; return l.ValueKind == JsonValueKind.Object ? JsonUtil.F(l, k, d) : d; }
    /// <summary>Metres from layout to whole blocks.</summary>
    static int LB(string k, float metres) => Math.Max(0, Mathf.RoundToInt(LF(k, metres) * Blocks.Inv));
    /// <summary>A weighted pick from layout[k] {name: weight} (defaults for missing names); always one roll, so the dice stay in step.</summary>
    static string PickW(string k, (string n, float w)[] defs, Func<float> rnd, Func<string, bool> ok)
    {
        float r = rnd(); var l = LayJ; JsonElement o = default;
        bool has = l.ValueKind == JsonValueKind.Object && l.TryGetProperty(k, out o) && o.ValueKind == JsonValueKind.Object;
        float sum = 0; var opts = new List<(string n, float w)>();
        foreach (var (n, w) in defs) { float ww = has ? JsonUtil.F(o, n, w) : w; if (ww > 0 && ok(n)) { opts.Add((n, ww)); sum += ww; } }
        if (opts.Count == 0) return "";
        float x = r * sum; foreach (var (n, w) in opts) { if (x < w) return n; x -= w; }
        return opts[^1].n;
    }
    static readonly (string, float)[] Shapes = { ("rect", 3f), ("L", 2f), ("cross", 1.5f), ("circle", 1.5f) };
    static readonly (string, float)[] Feats = { ("none", 2f), ("ledge", 1.3f), ("pit", 1f), ("chasm", 1f), ("dais", .7f), ("channel", 1f) };
    static readonly (string, float)[] Vaults = { ("0", 3f), ("2", 3f), ("4", 2f), ("6", 1f) };

    static (int x, int z) Nrm(int side) => side switch { 0 => (0, -1), 1 => (0, 1), 2 => (-1, 0), _ => (1, 0) };
    static bool GIn(int x, int z) => x >= 0 && z >= 0 && x < GW && z < GH;

    /// <summary>Inside a room's shape (its rectangle less the cut corners).</summary>
    static bool InShape(Room r, int x, int z)
    {
        if (x < r.X || z < r.Z || x >= r.X + r.W || z >= r.Z + r.H) return false;
        int lx = x - r.X, lz = z - r.Z;
        switch (r.Shape)
        {
            case "L": { int cx = (r.Corner & 1) == 0 ? lx : r.W - 1 - lx, cz = (r.Corner & 2) == 0 ? lz : r.H - 1 - lz; return !(cx < r.W / 2 - 1 && cz < r.H / 2 - 1); }
            case "cross": { int mx = Math.Min(lx, r.W - 1 - lx), mz = Math.Min(lz, r.H - 1 - lz); return !(mx < r.W / 3 && mz < r.H / 3); }
            case "circle": { float u = (lx + .5f - r.W / 2f) / (r.W / 2f), v = (lz + .5f - r.H / 2f) / (r.H / 2f); return u * u + v * v <= 1.1f; }
        }
        return true;
    }

    // ---------------------------------------------------------------- the plan
    /// <summary>Rooms, corridors, side rooms, alcoves, levels and features for an ordinary floor; returns the boss room. shaped = a block floor.</summary>
    static int Layout(JsonElement th, Func<int, int, int> ri, Func<float> rnd, bool[] grid, bool shaped, int seed)
    {
        _shaped = false; _ways.Clear(); _extra.Clear();
        // ---- a vertical floor (layout.vertical): stacked layers round a central well; its rooms here, its stairs and shafts below
        _vert = shaped && VertOn; _vFlights.Clear(); _vShaft.Clear(); _vDoors.Clear(); _vLink.Clear(); _vFix = Array.Empty<int>(); _vFl = Array.Empty<bool>(); _vTop = Array.Empty<int>();
        if (_vert) VerticalPlan(rnd);
        // ---- main rooms (as before: up to 9, 5-9 cells, two cells apart)
        for (int t = 0; !_vert && t < 60 && _rooms.Count < 9; t++)
        {
            int w = ri(5, 9), h = ri(5, 9), x = ri(2, GW - w - 3), z = ri(2, GH - h - 3); bool ok = true;
            foreach (var r in _rooms) if (x < r.X + r.W + 2 && x + w + 2 > r.X && z < r.Z + r.H + 2 && z + h + 2 > r.Z) { ok = false; break; }
            if (!ok) continue; _rooms.Add(new Room { X = x, Z = z, W = w, H = h, Cx = x + w / 2, Cz = z + h / 2 });
        }
        if (_rooms.Count < 3) { _rooms.Clear(); _rooms.Add(new Room { X = 3, Z = 3, W = 7, H = 7, Cx = 6, Cz = 6 }); _rooms.Add(new Room { X = 20, Z = 5, W = 7, H = 7, Cx = 23, Cz = 8 }); _rooms.Add(new Room { X = 20, Z = 24, W = 8, H = 8, Cx = 24, Cz = 28 }); }
        int mains = _rooms.Count;
        int bi = 0; float bd = -1; for (int i = 0; i < mains; i++) { float d = new Vector2(_rooms[i].Cx - _rooms[0].Cx, _rooms[i].Cz - _rooms[0].Cz).Length(); if (d > bd) { bd = d; bi = i; } }
        if (_vert) bi = mains - 1;   // the well at the bottom

        // ---- shapes and levels (the entry room stays a plain rectangle on level 0)
        int lvMin = (int)LF("levelMin", -1), lvMax = (int)LF("levelMax", 2); float up = LF("levelUp", .32f), down = LF("levelDown", .26f);
        for (int i = 0; i < mains && !_vert; i++)
        {
            var r = _rooms[i]; r.Corner = ri(0, 3);
            string sh = PickW("shapes", Shapes, rnd, n => n switch { "L" => r.W >= 6 && r.H >= 6, "cross" => r.W >= 7 && r.H >= 7, "circle" => r.W >= 6 && r.H >= 6, _ => true });
            float lr = rnd();
            if (i == 0) continue;
            r.Shape = sh == "" ? "rect" : sh;
            int d = lr < up ? 1 : lr < up + down ? -1 : 0; r.Lv = Math.Clamp(_rooms[i - 1].Lv + d, lvMin, lvMax);
        }
        foreach (var r in _rooms) for (int z = r.Z; z < r.Z + r.H; z++) for (int x = r.X; x < r.X + r.W; x++) if (InShape(r, x, z)) grid[z * GW + x] = true;

        // ---- corridors: the chain room to room (some two cells wide, bending either way), then loops between nearby rooms
        void Carve(int x, int z) { if (x >= 1 && z >= 1 && x < GW - 1 && z < GH - 1) grid[z * GW + x] = true; }
        void Corridor(Room a, Room b, bool xFirst, bool wide)
        {
            int x = a.Cx, z = a.Cz;
            void Step(bool alongX) { Carve(x, z); if (wide) { if (alongX) Carve(x, z + 1); else Carve(x + 1, z); } }
            void RunX() { while (x != b.Cx) { Step(true); x += Math.Sign(b.Cx - x); } }
            void RunZ() { while (z != b.Cz) { Step(false); z += Math.Sign(b.Cz - z); } }
            if (xFirst) { RunX(); RunZ(); } else { RunZ(); RunX(); }
            Carve(x, z);
        }
        float wideP = LF("wideCorridor", .3f);
        for (int i = 1; i < mains && !_vert; i++) { bool xf = rnd() < .5f, wd = rnd() < wideP; Corridor(_rooms[i - 1], _rooms[i], xf, wd); }
        var pairs = new List<(int d, int a, int b)>();
        for (int a = 0; a < mains && !_vert; a++) for (int b = a + 2; b < mains; b++)
        {
            int d = Math.Abs(_rooms[a].Cx - _rooms[b].Cx) + Math.Abs(_rooms[a].Cz - _rooms[b].Cz);
            if (d <= LF("loopDist", 20) && Math.Abs(_rooms[a].Lv - _rooms[b].Lv) <= 1) pairs.Add((d, a, b));
        }
        pairs.Sort((p, q) => p.d != q.d ? p.d.CompareTo(q.d) : p.a != q.a ? p.a.CompareTo(q.a) : p.b.CompareTo(q.b));
        int loops = ri((int)LF("loopsMin", 1), Math.Max((int)LF("loopsMin", 1), (int)LF("loopsMax", 2)));
        for (int k = 0; k < pairs.Count && k < loops; k++) Corridor(_rooms[pairs[k].a], _rooms[pairs[k].b], rnd() < .5f, false);
        if (_vert) foreach (int t in VerticalCells()) grid[t] = true;   // the flights, the back rooms' doors and the drop shafts

        // ---- side rooms off the main rooms (the first may be the secret one, sealed behind a mossy wall)
        bool Rock(int x, int z) => x >= 1 && z >= 1 && x < GW - 1 && z < GH - 1 && !grid[z * GW + x];
        int sideN = ri((int)LF("sideRoomsMin", 1), Math.Max((int)LF("sideRoomsMin", 1), (int)LF("sideRoomsMax", 3)));
        bool secret = rnd() < LF("secretChance", .5f); int wantSide = sideN + (secret ? 1 : 0); var seals = new List<int>();
        for (int t = 0, made = 0; t < 50 && made < wantSide; t++)
        {
            int hi = ri(1, mains - 1), side = ri(0, 3), len = ri(2, 3), w = ri(3, 4), h = ri(3, 4), along = ri(0, 1000);
            if (hi == bi) continue;
            var host = _rooms[hi]; var (nx, nz) = Nrm(side);
            int ix, iz;
            if (nz != 0) { ix = host.X + 1 + along % Math.Max(1, host.W - 2); iz = nz < 0 ? host.Z : host.Z + host.H - 1; }
            else { iz = host.Z + 1 + along % Math.Max(1, host.H - 2); ix = nx < 0 ? host.X : host.X + host.W - 1; }
            if (!grid[iz * GW + ix]) continue;
            bool ok = true;
            for (int k = 1; k <= len && ok; k++) { int x = ix + nx * k, z = iz + nz * k; ok = Rock(x, z) && Rock(x + nz, z + nx) && Rock(x - nz, z - nx); }
            if (!ok) continue;
            int ex = ix + nx * (len + 1), ez = iz + nz * (len + 1);   // the side room's first cell straight on
            int rx = nz != 0 ? ex - w / 2 : nx < 0 ? ex - w + 1 : ex, rz = nx != 0 ? ez - h / 2 : nz < 0 ? ez - h + 1 : ez;
            for (int z = rz - 1; z <= rz + h && ok; z++) for (int x = rx - 1; x <= rx + w && ok; x++) ok = Rock(x, z);
            if (!ok) continue;
            for (int k = 1; k <= len; k++) Carve(ix + nx * k, iz + nz * k);
            for (int z = rz; z < rz + h; z++) for (int x = rx; x < rx + w; x++) Carve(x, z);
            bool isSecret = secret && made == 0;
            _rooms.Add(new Room { X = rx, Z = rz, W = w, H = h, Cx = rx + w / 2, Cz = rz + h / 2, Lv = host.Lv, Base = host.Base, Kind = isSecret ? 2 : 1 });
            if (isSecret) seals.Add((iz + nz) * GW + ix + nx);
            made++;
        }

        // ---- which room each cell belongs to (alcoves count as corridor)
        _tRoom = new int[GW * GH]; Array.Fill(_tRoom, -1);
        for (int i = 0; i < _rooms.Count; i++) { var r = _rooms[i]; for (int z = r.Z; z < r.Z + r.H; z++) for (int x = r.X; x < r.X + r.W; x++) if (GIn(x, z) && grid[z * GW + x] && InShape(r, x, z) && _tRoom[z * GW + x] < 0) _tRoom[z * GW + x] = i; }
        if (_vert) VerticalTiles();

        // ---- dead-end treasure alcoves off the corridors
        int alcN = ri((int)LF("alcovesMin", 2), Math.Max((int)LF("alcovesMin", 2), (int)LF("alcovesMax", 4)));
        var corr = new List<int>(); for (int i = 0; i < GW * GH; i++) if (grid[i] && _tRoom[i] < 0) corr.Add(i);
        for (int t = 0, made = 0; t < 80 && made < alcN && corr.Count > 0; t++)
        {
            int c = corr[ri(0, corr.Count - 1)], side = ri(0, 3), deep = ri(1, 2); int cx = c % GW, cz = c / GW; var (nx, nz) = Nrm(side);
            bool ok = true;
            for (int k = 1; k <= deep + 1 && ok; k++) { int x = cx + nx * k, z = cz + nz * k; ok = Rock(x, z) && Rock(x + nz, z + nx) && Rock(x - nz, z - nx); }
            if (!ok) continue;
            for (int k = 1; k <= deep; k++) Carve(cx + nx * k, cz + nz * k);
            int ax = cx + nx * deep, az = cz + nz * deep;
            _rooms.Add(new Room { X = Math.Min(cx + nx, ax), Z = Math.Min(cz + nz, az), W = nx != 0 ? deep : 1, H = nz != 0 ? deep : 1, Cx = ax, Cz = az, Kind = 3, FS = side });
            made++;
        }

        // ---- features and vaults (rolled for every room, placed only on block floors)
        for (int i = 1; i < mains; i++)
        {
            var r = _rooms[i]; bool boss = i == bi;
            string f = PickW("features", Feats, rnd, n => n switch { "pit" => r.W >= 6 && r.H >= 6 && !boss, "chasm" => r.W >= 5 && r.H >= 7 && !boss, "ledge" => r.Shape == "rect" && r.W >= 5 && r.H >= 5 && !boss, "dais" => r.W >= 7 && r.H >= 7, "channel" => r.W >= 5 && r.H >= 6 && !boss, _ => true });
            float a = rnd(); int c = ri(0, 3);
            string v = PickW("vaults", Vaults, rnd, _ => true); r.Ceil = Mathf.RoundToInt((v == "" ? 0 : float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)) * Blocks.Inv);
            if (boss) r.Ceil = Math.Max(r.Ceil, LB("bossVault", 4f));
            if (shaped && f != "none" && f != "" && (!_vert || boss)) PlaceFeature(r, f, a, c, grid);   // (vertical: the layers are the depth; only the well's floor gets one)
            if (r.Feat == "ledge") r.Ceil = Math.Max(r.Ceil, LB("ledgeRise", 2.5f) + 2);
        }
        if (_vert) _rooms[bi].Ceil = _vAtCeil;   // the well stays open up to the top layer
        foreach (int s in seals) _tRoom[s] = -1;
        _keepT = DungeonGen.KeepTiles(grid, GW, GH, _rooms, bi);
        if (_vert) VerticalKeep();
        if (!shaped) { foreach (var r in _rooms) { r.Lv = 0; r.Ceil = 0; r.Feat = ""; } _tK = Array.Empty<byte>(); _lavaT = Array.Empty<bool>(); return bi; }

        // ---- heights, blocks and the walk check: if a room cannot be reached and left, drop the features, then the levels
        _tb = Math.Max(2, Mathf.RoundToInt(Tile * Blocks.Inv)); _bw = GW * _tb; _bd = GH * _tb;
        bool lavaPools = th.TryGetProperty("blocks", out var bt) && bt.TryGetProperty("lava", out var lv) && lv.ValueKind == JsonValueKind.True;
        _shaped = true;   // (CanStep reads the heights from here on)
        for (int pass = 0; pass < 3; pass++)
        {
            if (pass >= 1) foreach (var r in _rooms) r.Feat = "";
            if (pass >= 2) foreach (var r in _rooms) r.Lv = 0;
            if (pass >= 2 && _vert) VerticalFlatten();
            Kinds(grid, seals, lavaPools);
            Heights(grid);
            Columns(th, grid, seed);
            if (Walkable(grid, mains)) break;
            if (pass < 2) GD.Print($"[DUNGEON] floor {seed}: a room could not be reached on pass {pass}, simplifying");
        }
        return bi;
    }

    /// <summary>Lays a feature into a room (tile rectangle FX..FZ, FW x FH; FDir/FS the stair side). Leaves Feat empty if it does not fit.</summary>
    static void PlaceFeature(Room r, string f, float a, int c, bool[] grid)
    {
        bool InR(int x, int z) => InShape(r, x, z) && grid[z * GW + x];
        bool OutsideFloor(int x, int z) { foreach (var (dx, dz) in Dirs) { int nx = x + dx, nz = z + dz; if (GIn(nx, nz) && !InShape(r, nx, nz) && grid[nz * GW + nx]) return true; } return false; }
        switch (f)
        {
            case "pit":
            {
                int fw = 2 + (c & 1), fh = 2 + ((c >> 1) & 1);
                var spots = new List<(int, int)>();
                for (int z = r.Z + 1; z + fh <= r.Z + r.H - 1; z++) for (int x = r.X + 1; x + fw <= r.X + r.W - 1; x++)
                {
                    bool ok = !(r.Cx >= x && r.Cx < x + fw && r.Cz >= z && r.Cz < z + fh);
                    for (int zz = z; zz < z + fh && ok; zz++) for (int xx = x; xx < x + fw && ok; xx++) ok = InR(xx, zz) && InR(xx - 1, zz) && InR(xx + 1, zz) && InR(xx, zz - 1) && InR(xx, zz + 1);
                    if (ok) spots.Add((x, z));
                }
                if (spots.Count == 0) return;
                var (px, pz) = spots[Math.Min(spots.Count - 1, (int)(a * spots.Count))];
                r.FX = px; r.FZ = pz; r.FW = fw; r.FH = fh;
                float dx = r.Cx + .5f - (px + fw / 2f), dz = r.Cz + .5f - (pz + fh / 2f);   // the steps on the side facing the room's middle
                r.FDir = Math.Abs(dx) > Math.Abs(dz) ? (dx < 0 ? 2 : 3) : (dz < 0 ? 0 : 1);
                r.Feat = f; return;
            }
            case "chasm":
                foreach (int sg in (c & 1) == 0 ? new[] { 2, -2 } : new[] { -2, 2 })
                {
                    int fz = r.Cz + sg; if (fz < r.Z + 1 || fz > r.Z + r.H - 2) continue;
                    int x0 = -1, x1 = -1; bool bad = false;
                    for (int x = r.X; x < r.X + r.W; x++) if (InR(x, fz)) { if (x0 < 0) x0 = x; x1 = x; if (OutsideFloor(x, fz)) bad = true; }
                    if (bad || x0 < 0 || x1 - x0 < 3 || !InR(r.Cx, fz) || x0 == r.Cx) continue;
                    if (!InR(r.Cx, fz - 1) || !InR(r.Cx, fz + 1)) continue;
                    r.FX = x0; r.FW = x1 - x0 + 1; r.FZ = fz; r.FH = 1; r.FS = x0;   // FS: the stair tile (the west end)
                    r.Feat = f; return;
                }
                return;
            case "ledge":
            {
                int side = c; var (nx, nz) = Nrm(side);
                var row = new List<(int x, int z)>();
                if (nz != 0) { int z = nz < 0 ? r.Z : r.Z + r.H - 1; for (int x = r.X; x < r.X + r.W; x++) row.Add((x, z)); }
                else { int x = nx < 0 ? r.X : r.X + r.W - 1; for (int z = r.Z; z < r.Z + r.H; z++) row.Add((x, z)); }
                foreach (var e in a < .5f ? new[] { 0, row.Count - 1 } : new[] { row.Count - 1, 0 })
                {
                    var (sx, sz) = row[e];
                    if (OutsideFloor(sx, sz)) continue;   // a corridor comes in at this end: the stair goes at the other
                    r.FS = side; r.FX = sx; r.FZ = sz;   // FX/FZ: the stair tile
                    r.FDir = nz != 0 ? (e == 0 ? 1 : 0) : (e == 0 ? 3 : 2);   // the way the stair goes down: 0 +x, 1 -x, 2 +z, 3 -z
                    r.Feat = f; return;
                }
                return;
            }
            case "dais":
                for (int z = r.Cz - 1; z <= r.Cz + 1; z++) for (int x = r.Cx - 1; x <= r.Cx + 1; x++) if (!InR(x, z)) return;
                r.FX = r.Cx - 1; r.FZ = r.Cz - 1; r.FW = 3; r.FH = 3; r.Feat = f; return;
            case "channel":
            {
                int fz = r.Cz + ((c & 1) == 0 ? 1 : -1); if (fz < r.Z + 1 || fz > r.Z + r.H - 2) return;
                r.FZ = fz; r.FX = r.X + 1; r.FW = r.W - 2; r.FH = 1; r.Feat = f; return;
            }
        }
    }

    /// <summary>Tile kinds from the rooms' features.</summary>
    static void Kinds(bool[] grid, List<int> seals, bool lavaPools)
    {
        int n = GW * GH; _tK = new byte[n]; _lavaT = new bool[n];
        for (int i = 0; i < n; i++) _tK[i] = _tRoom[i] >= 0 ? KPlain : KCorr;
        foreach (int s in seals) _tK[s] = KSecret;
        if (_vert) foreach (var s in _vShaft) _tK[s.t] = KShaft;
        foreach (var r in _rooms)
        {
            if (r.Kind != 0) continue;
            bool InR(int x, int z) => GIn(x, z) && grid[z * GW + x] && InShape(r, x, z);
            switch (r.Feat)
            {
                case "pit": for (int z = r.FZ; z < r.FZ + r.FH; z++) for (int x = r.FX; x < r.FX + r.FW; x++) if (InR(x, z)) _tK[z * GW + x] = KPit; break;
                case "chasm": for (int x = r.FX; x < r.FX + r.FW; x++) if (InR(x, r.FZ)) _tK[r.FZ * GW + x] = KChasm; break;
                case "dais": for (int z = r.FZ; z < r.FZ + r.FH; z++) for (int x = r.FX; x < r.FX + r.FW; x++) _tK[z * GW + x] = KDais; break;
                case "ledge":
                {
                    var (nx, nz) = Nrm(r.FS);
                    if (nz != 0) { int z = nz < 0 ? r.Z : r.Z + r.H - 1; for (int x = r.X; x < r.X + r.W; x++) if (InR(x, z)) _tK[z * GW + x] = KLedge; }
                    else { int x = nx < 0 ? r.X : r.X + r.W - 1; for (int z = r.Z; z < r.Z + r.H; z++) if (InR(x, z)) _tK[z * GW + x] = KLedge; }
                    _tK[r.FZ * GW + r.FX] = KStair; break;
                }
            }
            // Ashen Depths: lava pools in two corners of each main room (as before), off the way to the boss and off features
            if (lavaPools) foreach (var (lx, lz) in new[] { (r.X, r.Z), (r.X + r.W - 1, r.Z + r.H - 1) })
                    if (InR(lx, lz) && !_keepT[lz * GW + lx] && _tK[lz * GW + lx] == KPlain) _lavaT[lz * GW + lx] = true;
        }
    }

    static int LvStep => LB("levelStep", 2.5f);
    static int Clr => Mathf.RoundToInt(WallH * Blocks.Inv);
    static int RoomBase(Room r) => _vert ? r.Base : r.Lv * LvStep;
    /// <summary>Metres between two room levels (0 on flat floors).</summary>
    static float LvStepM() => _shaped ? LvStep * Blocks.Size : 0f;

    /// <summary>Tile heights: rooms from their level and feature; corridors solved between the rooms they join (smooth stairs).</summary>
    static void Heights(bool[] grid)
    {
        int n = GW * GH; _tH = new int[n]; int rise = LB("ledgeRise", 2.5f), pit = LB("pitDepth", 2.5f), chasm = LB("chasmDepth", 5f), dais = LB("daisRise", 1f);
        int Room(int t) { var r = _rooms[_tRoom[t]]; int b = RoomBase(r); return _tK[t] switch { KDais => b + dais, KLedge or KStair => b + rise, KPit => b - pit, KChasm => b - chasm, _ => b }; }
        int Anchor(int t) { var r = _rooms[_tRoom[t]]; return _tK[t] is KLedge or KStair or KDais ? Room(t) : RoomBase(r); }
        var fixd = new bool[n]; var hv = new double[n]; var seen = new bool[n]; var q = new Queue<int>();
        for (int t = 0; t < n; t++)
        {
            if (!grid[t]) continue;
            if (_vert && _vFix.Length == n && _vFix[t] != int.MinValue) { fixd[t] = seen[t] = true; hv[t] = _tH[t] = _vFix[t]; q.Enqueue(t); continue; }   // a flight's own steps
            if (_tRoom[t] >= 0) { fixd[t] = true; hv[t] = _tH[t] = Room(t); continue; }
            int x = t % GW, z = t / GW; int best = int.MinValue;
            foreach (var (dx, dz) in Dirs) { int nx = x + dx, nz = z + dz; if (!GIn(nx, nz)) continue; int m = nz * GW + nx; if (grid[m] && _tRoom[m] >= 0) best = Math.Max(best, Anchor(m)); }
            if (best != int.MinValue) { fixd[t] = true; hv[t] = best; seen[t] = true; q.Enqueue(t); }
        }
        // a first guess from the nearest mouth, then relax: each corridor cell the mean of its neighbours (a straight ramp between two rooms)
        while (q.Count > 0)
        {
            int t = q.Dequeue(); int x = t % GW, z = t / GW;
            foreach (var (dx, dz) in Dirs) { int nx = x + dx, nz = z + dz; if (!GIn(nx, nz)) continue; int m = nz * GW + nx; if (!grid[m] || seen[m] || _tRoom[m] >= 0) continue; seen[m] = true; hv[m] = hv[t]; q.Enqueue(m); }
        }
        var free = new List<int>(); for (int t = 0; t < n; t++) if (grid[t] && !fixd[t]) free.Add(t);
        for (int it = 0; it < 900 && free.Count > 0; it++)
            foreach (int t in free)
            {
                int x = t % GW, z = t / GW; double s = 0; int k = 0;
                foreach (var (dx, dz) in Dirs) { int nx = x + dx, nz = z + dz; if (!GIn(nx, nz)) continue; int m = nz * GW + nx; if (grid[m] && (_tRoom[m] < 0 || fixd[m])) { s += _tRoom[m] >= 0 ? Anchor(m) : hv[m]; k++; } }
                if (k > 0) hv[t] = s / k;
            }
        for (int t = 0; t < n; t++) if (grid[t] && _tRoom[t] < 0) _tH[t] = (int)Math.Floor(hv[t] + .5);
    }

    static bool Smooth(byte k) => k is KPlain or KCorr or KDais or KSecret;

    /// <summary>Every block column: floor, ceiling, bridge deck, water and lava; statues, rubble and rails as extra blocks.</summary>
    static void Columns(JsonElement th, bool[] grid, int seed)
    {
        int tb = _tb, bw = _bw, bd = _bd, clr = Clr, n = bw * bd, head = LB("headroom", 2.5f), rise = LB("ledgeRise", 2.5f);
        _cF = new short[n]; _cC = new short[n]; _cDeck = new short[n]; Array.Fill(_cDeck, (short)-999); _cFl = new byte[n]; _cFd = new byte[n]; _extra.Clear(); SealCells.Clear(); SealHost = null;
        var bt = th.TryGetProperty("blocks", out var b0) && b0.ValueKind == JsonValueKind.Object ? b0 : default;
        string BS(string k, string d) => bt.ValueKind == JsonValueKind.Object ? JsonUtil.S(bt, k, d) : d;
        byte Id(string k, string d) { byte id = Blocks.Id(BS(k, d)); return id != 0 ? id : Blocks.Id(d); }
        string chasmFluid = BS("chasm", "water"); byte rail = Id("rail", "fence_dark"), statue = Id("statue", "stone_bricks"), statueTop = Id("statueHead", "rune_stone"), rubble = Id("rubble", "cobblestone"), seal = Id("seal", "mossy_bricks");
        for (int tz = 0; tz < GH; tz++) for (int tx = 0; tx < GW; tx++)
        {
            int t = tz * GW + tx; if (!grid[t]) continue;
            int own = _tH[t]; byte k = _tK[t]; int rix = _tRoom[t]; var r = rix >= 0 ? _rooms[rix] : null; int rb = r != null ? RoomBase(r) : own;
            for (int sz = 0; sz < tb; sz++) for (int sx = 0; sx < tb; sx++)
            {
                int bx = tx * tb + sx, bz = tz * tb + sz, ci = bz * bw + bx, h = own; byte fl = 0, fd = 0;
                switch (k)
                {
                    case KStair:
                    {   // down along the ledge, one block a step, to the room floor
                        int s = r!.FDir switch { 0 => sx, 1 => tb - 1 - sx, 2 => sz, _ => tb - 1 - sz };
                        h = own - (int)MathF.Round((s + 1) * rise / (float)tb); break;
                    }
                    case KPit:
                    {
                        int d = r!.FDir switch { 0 => bz - r.FZ * tb, 1 => (r.FZ + r.FH) * tb - 1 - bz, 2 => bx - r.FX * tb, _ => (r.FX + r.FW) * tb - 1 - bx };
                        h = Math.Max(own, rb - 1 - d); break;
                    }
                    case KChasm:
                        if (tx == r!.FS) h = own + (int)MathF.Round((tb - 1 - sx) * (rb - 1 - own) / (float)(tb - 1));   // the stair out, up to the west wall
                        else if (chasmFluid == "lava") { fl = 2; fd = 1; }
                        else if (chasmFluid == "water") { fl = 1; fd = 2; }
                        if (tx == r.Cx && sx >= 1 && sx <= tb - 2)
                        {
                            _cDeck[ci] = (short)(rb - 1);
                            if (sx == 1 || sx == tb - 2) AddX(ci, rb, rail);
                        }
                        break;
                    case KLedge: case KShaft: break;
                    default: h = SmoothH(bx, bz, own, grid); break;
                }
                if (r != null && r.Feat == "channel" && k == KPlain && tz == r.FZ && tx > r.X && tx < r.X + r.W - 1 && (sz == tb / 2 - 1 || sz == tb / 2)) { fl = 1; fd = 1; }
                if (_lavaT.Length == GW * GH && _lavaT[t]) { fl = 2; fd = 1; }
                int c;
                if (r != null)
                {
                    int lx = bx - r.X * tb, lz = bz - r.Z * tb, dw = Math.Max(0, Math.Min(Math.Min(lx, r.W * tb - 1 - lx), Math.Min(lz, r.H * tb - 1 - lz)));
                    c = rb + clr + (r.Atrium ? r.Ceil : Math.Min(r.Ceil, dw * r.Ceil / tb));   // a stepped vault: higher toward the middle (the well: flat, up to the top layer)
                }
                else c = h + clr;
                c = Math.Max(c, h + head); if (_cDeck[ci] > -999) c = Math.Max(c, _cDeck[ci] + 1 + head);
                if (_vert && _vTop.Length == GW * GH) c = Math.Max(c, _vTop[t]);   // a drop shaft up to the layer above, the well's stair open to its vault
                _cF[ci] = (short)h; _cC[ci] = (short)c; _cFl[ci] = fl; _cFd[ci] = fd;
            }
            // the secret room's seal: a wall two blocks thick across the doorway, on the side of the room it hides from
            if (k == KSecret)
                foreach (var (dx, dz) in Dirs)
                {
                    int nx = tx + dx, nz = tz + dz; if (!GIn(nx, nz) || !grid[nz * GW + nx] || _tRoom[nz * GW + nx] < 0 || _rooms[_tRoom[nz * GW + nx]].Kind != 0) continue;
                    for (int sz = 0; sz < tb; sz++) for (int sx = 0; sx < tb; sx++)
                    {
                        int edge = dx > 0 ? tb - 1 - sx : dx < 0 ? sx : dz > 0 ? tb - 1 - sz : sz; if (edge >= 2) continue;
                        int ci = (tz * tb + sz) * bw + tx * tb + sx; for (int y = _cF[ci]; y < _cC[ci]; y++) { AddX(ci, y, seal); SealCells.Add(new Vector3I(Mathf.RoundToInt(Origin.X * Blocks.Inv) + tx * tb + sx, y, Mathf.RoundToInt(Origin.Z * Blocks.Inv) + tz * tb + sz)); }
                    }
                    SealHost = (nx, nz, -dx, -dz);   // the lever stands in this tile of the room it opens from (DungeonProps.cs)
                    break;
                }
            // the ledge's parapet: rails on its inner edge, with a gap now and then to jump down
            if (k == KLedge && r != null)
            {
                var (nx, nz) = Nrm(r.FS);
                for (int i = 0; i < tb; i++)
                {
                    int sx = nx != 0 ? (nx < 0 ? tb - 1 : 0) : i, sz = nz != 0 ? (nz < 0 ? tb - 1 : 0) : i;
                    int along = nx != 0 ? tz * tb + i : tx * tb + i; if (along % 7 == 3) continue;
                    int ci = (tz * tb + sz) * bw + tx * tb + sx; AddX(ci, own, rail);
                }
            }
        }
        if (_vert) VerticalRails(grid, rail);
        // statues by the walls of the main rooms (a pair facing each other) and rubble heaps: blocks, off the way to the boss
        var rr = new Random(seed + 101);
        for (int i = 1; i < _rooms.Count; i++)
        {
            var r = _rooms[i]; if (r.Kind != 0) continue;
            bool Plain(int x, int z) => GIn(x, z) && grid[z * GW + x] && _tRoom[z * GW + x] == i && _tK[z * GW + x] == KPlain && !_keepT[z * GW + x] && !_lavaT[z * GW + x];
            bool Shut(int x, int z) => !GIn(x, z) || !grid[z * GW + x];
            if (rr.NextDouble() < LF("statueChance", .55f))
            {
                bool alongZ = rr.NextDouble() < .5;
                foreach (int side in alongZ ? new[] { 0, 1 } : new[] { 2, 3 })
                {
                    var (nx, nz) = Nrm(side);
                    int tx = nz != 0 ? r.Cx : nx < 0 ? r.X : r.X + r.W - 1, tz = nx != 0 ? r.Cz : nz < 0 ? r.Z : r.Z + r.H - 1;
                    if (!Plain(tx, tz) || !Shut(tx + nx, tz + nz) || !Plain(tx - nx, tz - nz)) continue;
                    int cx = tx * tb + tb / 2, cz = tz * tb + tb / 2;   // two blocks in from the wall
                    if (nx != 0) cx = nx < 0 ? tx * tb + 2 : tx * tb + tb - 3; else cz = nz < 0 ? tz * tb + 2 : tz * tb + tb - 3;
                    int f = _cF[cz * bw + cx];
                    for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++) AddX((cz + dz) * bw + cx + dx, f, statue);
                    for (int y = 1; y <= 3; y++) AddX(cz * bw + cx, f + y, statue);
                    if (nz != 0) { AddX(cz * bw + cx - 1, f + 3, statue); AddX(cz * bw + cx + 1, f + 3, statue); }
                    else { AddX((cz - 1) * bw + cx, f + 3, statue); AddX((cz + 1) * bw + cx, f + 3, statue); }
                    AddX(cz * bw + cx, f + 4, statueTop);
                }
            }
            int heaps = rr.Next(0, 3);
            for (int hpi = 0; hpi < heaps; hpi++)
            {
                int tx = r.X + rr.Next(r.W), tz = r.Z + rr.Next(r.H);
                if (!Plain(tx, tz)) continue;
                bool edge = false; foreach (var (dx, dz) in Dirs) if (Shut(tx + dx, tz + dz)) edge = true;
                if (!edge) continue;
                int cx = tx * tb + 1 + rr.Next(tb - 2), cz = tz * tb + 1 + rr.Next(tb - 2), cnt = 4 + rr.Next(5);
                for (int k2 = 0; k2 < cnt; k2++)
                {
                    int x = cx + rr.Next(-1, 2), z = cz + rr.Next(-1, 2), ci = z * bw + x; if (x < 0 || z < 0 || x >= bw || z >= bd) continue;
                    AddX(ci, _cF[ci], rubble); if (rr.NextDouble() < .3) AddX(ci, _cF[ci] + 1, rubble);
                }
            }
        }
        // per tile: the lowest and highest place to stand, and any water or lava (no KayKit floor tile there)
        _tLo = new int[GW * GH]; _tHi = new int[GW * GH]; _tWet = new bool[GW * GH];
        for (int tz = 0; tz < GH; tz++) for (int tx = 0; tx < GW; tx++)
        {
            int t = tz * GW + tx; if (!grid[t]) continue; int lo = int.MaxValue, hi = int.MinValue; bool wet = false;
            for (int sz = 0; sz < tb; sz++) for (int sx = 0; sx < tb; sx++)
            {
                int ci = (tz * tb + sz) * bw + tx * tb + sx; int f = _cF[ci]; lo = Math.Min(lo, f); hi = Math.Max(hi, f);
                if (_cDeck[ci] > -999) hi = Math.Max(hi, _cDeck[ci] + 1);
                if (_cFd[ci] > 0) wet = true;
            }
            _tLo[t] = lo; _tHi[t] = hi; _tWet[t] = wet;
        }
    }
    static void AddX(int ci, int y, byte id)
    {
        if (ci < 0 || ci >= _cF.Length || id == 0) return;
        if (!_extra.TryGetValue(ci, out var l)) _extra[ci] = l = new List<(short, byte)>();
        l.Add(((short)y, id));
    }

    /// <summary>A smooth tile's column height: blended with its smooth neighbours (stairs where heights differ), one block a step at most two.</summary>
    static int SmoothH(int bx, int bz, int own, bool[] grid)
    {
        int tb = _tb; float fx = (bx + .5f) / tb - .5f, fz = (bz + .5f) / tb - .5f; int x0 = (int)MathF.Floor(fx), z0 = (int)MathF.Floor(fz); float ax = fx - x0, az = fz - z0;
        int ot = bz / tb * GW + bx / tb;
        float V(int x, int z)
        {
            if (!GIn(x, z)) return own; int t = z * GW + x;
            if (!grid[t] || !Smooth(_tK[t]) || Math.Abs(_tH[t] - own) > 2 * tb || Apart(t, ot)) return own;
            return _tH[t];
        }
        float a = Mathf.Lerp(V(x0, z0), V(x0 + 1, z0), ax), b = Mathf.Lerp(V(x0, z0 + 1), V(x0 + 1, z0 + 1), ax);
        return (int)MathF.Floor(Mathf.Lerp(a, b, az) + .5f);
    }

    // ---------------------------------------------------------------- vertical floors (data/dungeons.json layout.vertical)
    // 2026-12-05 the owner: "make the dungeon level more vertical with layers rather than wide area". A smaller square floor: a central
    // well (the boss room) and round it, one side each, the layers spiralling down. Each layer is a hall open onto the well (a railed
    // balcony looking down to the boss and across to the other layers) and a back room behind it. A layer goes down to the next by a
    // stair flight round the corner between their sides (fixed steps, gentle enough for heroes and monsters alike), or by dropping through
    // a shaft at that corner (one way); the last layer walks down a stair along the well's wall to the boss. A block column still has one
    // floor (the blocks are a height field), so the layers sit side by side at falling heights rather than over each other; the open well,
    // as high as the top layer's ceiling, is what makes them read as stacked. Monsters walk the flights (WayTo, CanStep: no drops over 3 m).
    static bool _vert;
    static int _vAtCeil;
    static int[] _vFix = Array.Empty<int>(), _vTop = Array.Empty<int>();   // per tile: a flight's fixed height, a raised ceiling (blocks)
    static bool[] _vFl = Array.Empty<bool>();                                // per tile: one of a flight's steps
    static readonly HashSet<long> _vLink = new();                            // tile pairs that blend: a flight's own steps and its two mouths
    static readonly List<(int[] tiles, int[] hts, int up, int down, int top)> _vFlights = new();
    static readonly List<(int t, int room, int top)> _vShaft = new();       // drop shafts: tile, the room below, the ceiling of the layer above
    static readonly List<int> _vDoors = new();                              // back rooms' doorways

    static JsonElement VertJ { get { var l = LayJ; return l.ValueKind == JsonValueKind.Object && l.TryGetProperty("vertical", out var v) && v.ValueKind == JsonValueKind.Object ? v : default; } }
    static float VF(string k, float d) { var v = VertJ; return v.ValueKind == JsonValueKind.Object ? JsonUtil.F(v, k, d) : d; }
    static bool VertOn => VertJ.ValueKind == JsonValueKind.Object && VF("on", 1f) > 0;
    // sizes in tiles: the well's side, the band each layer has round it, a hall's depth
    static int VA => Math.Max(5, (int)VF("well", 8));
    static int VD => Math.Max(3, (int)VF("hall", 5));
    static int VB => Math.Max(VD + 3, (int)VF("band", 10));
    /// <summary>The floor's square side in tiles: 40 as before, or the vertical floor's (a border, the well and a band each side).</summary>
    static int GridFor(bool blocks)
    {
        _doc ??= JsonUtil.Load("res://data/dungeons.json");
        return blocks && VertOn ? 2 + VA + 2 * VB : 40;
    }
    static long LinkKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
    /// <summary>Two neighbouring tiles that must not blend into one slope: a flight and anything but its own steps and mouths, or two rooms (layers).</summary>
    static bool Apart(int a, int b)
    {
        if (!_vert || a == b || a < 0 || b < 0) return false;
        if (_vFl.Length == _tRoom.Length && (_vFl[a] || _vFl[b])) return !_vLink.Contains(LinkKey(a, b));
        return _tRoom[a] >= 0 && _tRoom[b] >= 0 && _tRoom[a] != _tRoom[b];
    }

    /// <summary>The rooms of a vertical floor (halls and back rooms per layer, then the well) and its flights, doorways and shafts, planned on
    /// the north side and turned a quarter per layer. Layers by depth (layersMin + one per layersEvery floors, up to layersMax), each
    /// layerMin..layerMax m above the next; the well's floor is y 0, so the top layer is the highest (no floor goes under the block world).</summary>
    static void VerticalPlan(Func<float> rnd)
    {
        int A = VA, B = VB, D = VD, p = 1, G = GW, clr = Clr, F = Math.Clamp((int)VF("flightOut", 3), 2, D - 1);
        int back = Math.Min((int)VF("back", 3), B - D - 2);   // the rows behind a hall: its back room, the doorway row, a rock row
        int lmin = Math.Clamp((int)VF("layersMin", 3), 2, 5), lmax = Math.Clamp((int)VF("layersMax", 5), lmin, 5);
        int L = Math.Clamp(lmin + (Depth - 1) / Math.Max(1, (int)VF("layersEvery", 2)), lmin, lmax), ring = L - 1;
        float hMin = VF("layerMin", 8f), hMax = Mathf.Max(hMin, VF("layerMax", 14f));
        var bs = new int[L]; for (int k = L - 2; k >= 0; k--) bs[k] = bs[k + 1] + Math.Max(4, Mathf.RoundToInt((hMin + rnd() * (hMax - hMin)) * Blocks.Inv));
        (int x, int z) Rot(int x, int z, int s) { for (int i = 0; i < s; i++) (x, z) = (G - 1 - z, x); return (x, z); }
        int T(int x, int z, int s) { var (rx, rz) = Rot(x, z, s); return rz * G + rx; }
        Room Box(int x0, int z0, int x1, int z1, int s, int b, int lv)
        {
            var (ax, az) = Rot(x0, z0, s); var (bx, bz) = Rot(x1, z1, s);
            int X = Math.Min(ax, bx), Z = Math.Min(az, bz), W = Math.Abs(ax - bx) + 1, H = Math.Abs(az - bz) + 1;
            return new Room { X = X, Z = Z, W = W, H = H, Cx = X + W / 2, Cz = Z + H / 2, Base = b, Lv = lv };
        }
        // (north side: the hall x p+B .. p+B+A-1, z p+B-D .. p+B-1, its inner row on the well; the corner to the east leads to the next side)
        var hall = new int[ring];
        for (int k = 0; k < ring; k++)
        {
            hall[k] = _rooms.Count; _rooms.Add(Box(p + B, p + B - D, p + B + A - 1, p + B - 1, k, bs[k], -k));
            if (back < 2) continue;
            int bz1 = p + B - D - 2;
            _rooms.Add(Box(p + B + 1, bz1 - back + 1, p + B + A - 2, bz1, k, bs[k], -k));
            _vDoors.Add(T(p + B + A / 2, p + B - D - 1, k));
        }
        _vAtCeil = bs[0] + Mathf.RoundToInt(VF("wellVault", 6f) * Blocks.Inv);
        _rooms.Add(new Room { X = p + B, Z = p + B, W = A, H = A, Cx = p + B + A / 2, Cz = p + B + A / 2, Base = 0, Lv = -ring, Atrium = true, Ceil = _vAtCeil });
        float shaftP = VF("shaftChance", .75f);
        for (int k = 0; k < ring; k++)
        {
            var tiles = new List<int>(); int up, down, top = 0, drop;
            if (k < ring - 1)
            {   // out along the hall's back row into the corner, then round to the next hall's first row
                for (int j = 0; j <= F; j++) tiles.Add(T(p + B + A + j, p + B - D, k));
                for (int i = 1; i < D; i++) tiles.Add(T(p + B + A + F, p + B - D + i, k));
                up = T(p + B + A - 1, p + B - D, k); down = T(p + B + A + F, p + B, k); drop = bs[k] - bs[k + 1];
                if (rnd() < shaftP) _vShaft.Add((T(p + B + A, p + B - 1, k), hall[k + 1], bs[k] + clr));   // beside both halls' corners
            }
            else
            {   // the last layer: down the well's wall under its own balcony, open to the well's vault
                for (int i = 0; i < A; i++) tiles.Add(T(p + B + A - 1 - i, p + B, k));
                up = T(p + B + A - 1, p + B - 1, k); down = T(p + B, p + B + 1, k); drop = bs[k]; top = clr + _vAtCeil;
            }
            int n = tiles.Count; var hts = new int[n];
            for (int i = 0; i < n; i++) hts[i] = bs[k] - (int)MathF.Round((i + 1) * drop / (float)(n + 1));
            _vFlights.Add((tiles.ToArray(), hts, up, down, top));
        }
    }
    /// <summary>The cells the plan opens besides its rooms.</summary>
    static IEnumerable<int> VerticalCells()
    {
        foreach (var f in _vFlights) foreach (int t in f.tiles) yield return t;
        foreach (int t in _vDoors) yield return t;
        foreach (var s in _vShaft) yield return s.t;
    }
    /// <summary>After the rooms claim their cells: flights are corridors with fixed steps (the last one runs inside the well's square), a
    /// shaft belongs to the room it drops into.</summary>
    static void VerticalTiles()
    {
        int n = GW * GH; _vFix = new int[n]; Array.Fill(_vFix, int.MinValue); _vFl = new bool[n]; _vTop = new int[n]; _vLink.Clear();
        foreach (var f in _vFlights)
        {
            for (int i = 0; i < f.tiles.Length; i++)
            {
                int t = f.tiles[i]; _tRoom[t] = -1; _vFl[t] = true; _vFix[t] = f.hts[i]; _vTop[t] = f.top;
                _vLink.Add(LinkKey(t, i == 0 ? f.up : f.tiles[i - 1]));
            }
            _vLink.Add(LinkKey(f.tiles[^1], f.down));
        }
        foreach (var s in _vShaft) { _tRoom[s.t] = s.room; _vTop[s.t] = s.top; }
    }
    /// <summary>The flights, their mouths and the shafts with their edges: kept clear (no lava pool, statue or rubble in the way).</summary>
    static void VerticalKeep()
    {
        void K(int t) { if (t >= 0 && t < _keepT.Length) _keepT[t] = true; }
        foreach (var f in _vFlights) { foreach (int t in f.tiles) K(t); K(f.up); K(f.down); }
        foreach (int t in _vDoors) K(t);
        foreach (var s in _vShaft) { K(s.t); int x = s.t % GW, z = s.t / GW; foreach (var (dx, dz) in Dirs) if (GIn(x + dx, z + dz)) K((z + dz) * GW + x + dx); }
    }
    /// <summary>The walk check failed twice: one flat level after all (the flights become plain corridors, the shafts plain floor).</summary>
    static void VerticalFlatten()
    {
        _vert = false; int cap = LB("bossVault", 4f); _vShaft.Clear();
        foreach (var r in _rooms) { r.Atrium = false; r.Ceil = Math.Min(r.Ceil, cap); }
    }
    /// <summary>Parapets (rail blocks) along every edge where the floor falls more than railDrop m to another layer or off a flight's side,
    /// except into a drop shaft; railGap > 0 leaves a gap every railGap blocks to jump through.</summary>
    static void VerticalRails(bool[] grid, byte rail)
    {
        int tb = _tb, bw = _bw, drop = Mathf.RoundToInt(VF("railDrop", 2f) * Blocks.Inv), gap = (int)VF("railGap", 0f);
        for (int tz = 0; tz < GH; tz++) for (int tx = 0; tx < GW; tx++)
        {
            int t = tz * GW + tx; if (!grid[t] || _tK[t] == KShaft) continue;
            foreach (var (dx, dz) in Dirs)
            {
                int nx = tx + dx, nz = tz + dz; if (!GIn(nx, nz)) continue; int m = nz * GW + nx;
                if (!grid[m] || _tK[m] == KShaft || !Apart(t, m) || _tH[t] - _tH[m] <= drop) continue;
                for (int i = 0; i < tb; i++)
                {
                    int sx = dx > 0 ? tb - 1 : dx < 0 ? 0 : i, sz = dz > 0 ? tb - 1 : dz < 0 ? 0 : i;
                    int along = dx != 0 ? tz * tb + i : tx * tb + i; if (gap > 0 && along % gap == gap / 2) continue;
                    int ci = (tz * tb + sz) * bw + tx * tb + sx; AddX(ci, _cF[ci], rail);
                }
            }
        }
    }

    // ---------------------------------------------------------------- walking
    /// <summary>A step from tile a to its neighbour b: up at most one metre (two blocks), any drop (monsters: at most three metres, and no secret walls).</summary>
    static bool CanStep(int a, int b, bool mob)
    {
        if (b < 0 || b >= _grid.Length || !_grid[b]) return false;
        if (!_shaped || _tLo.Length != _grid.Length) return true;
        if (mob && _tK[b] == KSecret) return false;
        if (_tLo[b] - _tHi[a] > 2) return false;
        if (mob && _tLo[a] - _tHi[b] > Mathf.RoundToInt(3f * Blocks.Inv)) return false;
        return true;
    }
    /// <summary>Every room (not the secret one) can be reached from the entry, and the entry from it.</summary>
    static bool Walkable(bool[] grid, int mains)
    {
        var keep = _grid; _grid = grid;   // (CanStep reads _grid)
        try
        {
            int n = GW * GH, s = _rooms[0].Cz * GW + _rooms[0].Cx;
            var fwd = new bool[n]; var back = new bool[n]; var q = new Queue<int>();
            fwd[s] = true; q.Enqueue(s);
            while (q.Count > 0) { int t = q.Dequeue(), x = t % GW, z = t / GW; foreach (var (dx, dz) in Dirs) { int nx = x + dx, nz = z + dz; if (!GIn(nx, nz)) continue; int m = nz * GW + nx; if (!fwd[m] && CanStep(t, m, false)) { fwd[m] = true; q.Enqueue(m); } } }
            back[s] = true; q.Enqueue(s);
            while (q.Count > 0) { int t = q.Dequeue(), x = t % GW, z = t / GW; foreach (var (dx, dz) in Dirs) { int nx = x + dx, nz = z + dz; if (!GIn(nx, nz)) continue; int m = nz * GW + nx; if (!back[m] && CanStep(m, t, false)) { back[m] = true; q.Enqueue(m); } } }
            foreach (var r in _rooms)
            {
                if (r.Kind == 2) continue; int c = r.Cz * GW + r.Cx;
                if (!fwd[c] || !back[c]) return false;
            }
            return true;
        }
        finally { _grid = keep; }
    }

    static int TileOf(Vector3 global)
    {
        int x = Mathf.FloorToInt((global.X - Origin.X) / Tile), z = Mathf.FloorToInt((global.Z - Origin.Z) / Tile);
        return GIn(x, z) ? z * GW + x : -1;
    }
    /// <summary>Monsters walking home: the centre of the next cell on the shortest way there (round walls, up the stairs, over the bridge).</summary>
    public static Vector3 WayTo(Vector3 from, Vector3 to)
    {
        if (!Active || _grid.Length != GW * GH) return to;
        int a = TileOf(from), g = TileOf(to); if (a < 0 || g < 0 || a == g || !_grid[g]) return to;
        if (!_ways.TryGetValue(g, out var dist))
        {
            if (_ways.Count > 96) _ways.Clear();
            dist = new int[GW * GH]; Array.Fill(dist, -1); dist[g] = 0; var q = new Queue<int>(); q.Enqueue(g);
            while (q.Count > 0) { int t = q.Dequeue(), x = t % GW, z = t / GW; foreach (var (dx, dz) in Dirs) { int nx = x + dx, nz = z + dz; if (!GIn(nx, nz)) continue; int m = nz * GW + nx; if (dist[m] < 0 && _grid[m] && CanStep(m, t, true)) { dist[m] = dist[t] + 1; q.Enqueue(m); } } }
            _ways[g] = dist;
        }
        if (dist[a] <= 0) return to;
        int best = -1, bdst = dist[a], ax = a % GW, az = a / GW;
        foreach (var (dx, dz) in Dirs) { int nx = ax + dx, nz = az + dz; if (!GIn(nx, nz)) continue; int m = nz * GW + nx; if (dist[m] >= 0 && dist[m] < bdst && CanStep(a, m, true)) { bdst = dist[m]; best = m; } }
        if (best < 0 || best == g) return to;
        var c = CellCentre(best % GW, best / GW); return new Vector3(c.X, from.Y, c.Y);
    }

    // ---------------------------------------------------------------- heights for placing things (Root space, metres)
    static int ColAt(float lx, float lz)
    {
        if (!_shaped) return -1; int bx = (int)MathF.Floor(lx * Blocks.Inv), bz = (int)MathF.Floor(lz * Blocks.Inv);
        return bx < 0 || bz < 0 || bx >= _bw || bz >= _bd ? -1 : bz * _bw + bx;
    }
    /// <summary>Where a body stands here (m, in the floor's own space): the floor, or a bridge deck. 0 on flat floors and raid lairs.</summary>
    public static float GroundY(float lx, float lz) { int ci = ColAt(lx, lz); if (ci < 0) return 0f; int d = _cDeck[ci]; return (d > -999 ? d + 1 : _cF[ci]) * Blocks.Size; }
    /// <summary>The ceiling over this spot (m, the floor's own space).</summary>
    public static float CeilY(float lx, float lz) { int ci = ColAt(lx, lz); return ci < 0 ? WallH : _cC[ci] * Blocks.Size; }
    /// <summary>A spot to stand: on floor (or a deck), not in water or lava, not over a chasm, not in a sealed doorway.</summary>
    static bool StandOk(float lx, float lz)
    {
        int tx = Mathf.FloorToInt(lx / Tile), tz = Mathf.FloorToInt(lz / Tile); if (!Floor(tx, tz)) return false;
        int ci = ColAt(lx, lz); if (ci < 0) return true;
        if (_cFd[ci] > 0) return false; byte k = _tK[tz * GW + tx];
        if (k == KSecret) return false;
        return k != KChasm || _cDeck[ci] > -999;
    }
    /// <summary>An even room cell for braziers, pillars and props: plain floor, one level, dry.</summary>
    static bool PlainAt(float lx, float lz)
    {
        int tx = Mathf.FloorToInt(lx / Tile), tz = Mathf.FloorToInt(lz / Tile); if (!Floor(tx, tz)) return false;
        if (!_shaped) return true; int t = tz * GW + tx;
        return _tK[t] is KPlain or KDais && _tLo[t] == _tHi[t] && !_tWet[t];
    }
    /// <summary>The spot itself if a body can stand there, else the nearest cell centre that can (spawns and chests in shaped rooms).</summary>
    static Vector2 Snap(float lx, float lz)
    {
        if (!_shaped || StandOk(lx, lz)) return new Vector2(lx, lz);
        int tx = Mathf.FloorToInt(lx / Tile), tz = Mathf.FloorToInt(lz / Tile); float jx = lx / Tile - tx - .5f, jz = lz / Tile - tz - .5f;
        for (int rad = 1; rad <= 4; rad++)
        {
            Vector2? best = null; float bd = 1e9f;
            for (int dz = -rad; dz <= rad; dz++) for (int dx = -rad; dx <= rad; dx++)
            {
                if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != rad) continue;
                float cx = (tx + dx + .5f + jx * .5f) * Tile, cz = (tz + dz + .5f + jz * .5f) * Tile;
                if (!StandOk(cx, cz)) continue; float d = dx * dx + dz * dz; if (d < bd) { bd = d; best = new Vector2(cx, cz); }
            }
            if (best is Vector2 v) return v;
        }
        return new Vector2(lx, lz);
    }

    // ---------------------------------------------------------------- for DungeonKit (KayKit pieces follow the levels)
    /// <summary>A cell whose floor is one dry level (a KayKit floor tile fits), and that level (m).</summary>
    public static bool TileFlat(int x, int z, out float y)
    {
        y = 0; if (!_shaped) return true; if (!Floor(x, z)) return false; int t = z * GW + x;
        y = _tLo[t] * Blocks.Size; return _tLo[t] == _tHi[t] && !_tWet[t] && _tK[t] != KSecret && _tK[t] != KChasm;
    }
    /// <summary>A wall face on floor cell (x, z), the wall toward (-dx, -dz): its lowest floor and lowest ceiling along that edge (m).</summary>
    public static (float lo, float top) EdgeSpan(int x, int z, int dx, int dz)
    {
        if (!_shaped || !Floor(x, z)) return (0f, WallH);
        int tb = _tb, lo = int.MaxValue, top = int.MaxValue;
        for (int i = 0; i < tb; i++)
        {
            int sx = dx > 0 ? 0 : dx < 0 ? tb - 1 : i, sz = dz > 0 ? 0 : dz < 0 ? tb - 1 : i;
            int ci = (z * tb + sz) * _bw + x * tb + sx; lo = Math.Min(lo, _cF[ci]); top = Math.Min(top, _cC[ci]);
        }
        return (lo * Blocks.Size, top * Blocks.Size);
    }
    /// <summary>The cell's lowest place to stand (m): doorway arches and corner pillars stand there.</summary>
    public static float TileLo(int x, int z) => _shaped && Floor(x, z) ? _tLo[z * GW + x] * Blocks.Size : 0f;
    /// <summary>A cell KayKit may dress (props against the wall): plain floor of a room, one dry level.</summary>
    public static bool TilePlain(int x, int z) => PlainAt((x + .5f) * Tile, (z + .5f) * Tile);

    // ---------------------------------------------------------------- the blocks
    /// <summary>A shaped floor as blocks: wall rock (bedrock at the very bottom, top and the grid's edge), floors at their heights with
    /// stairs, vaulted ceilings, decks, water and lava, the secret room's mossy seal, and the extra blocks. The way from the entry to the
    /// boss is protected (floor and deck never break) and kept clear of placed blocks, as before.</summary>
    sealed class ShapeGen : IBlockGen
    {
        public int MinY { get; } public int MaxY { get; }
        readonly bool[] _g, _keep; readonly int _ox, _oz, _gw, _gh, _tb, _bw, _bd;
        readonly short[] _f, _c, _deck; readonly byte[] _fl, _fd; readonly Dictionary<int, List<(short y, byte id)>> _ex;
        readonly byte _floor, _wall, _ceil, _bed, _bridge;
        public ShapeGen(bool[] grid, string floor, string wall, string ceil, string bridge)
        {
            _g = grid; _keep = _keepT; _gw = GW; _gh = GH; _tb = Dungeon._tb; _bw = Dungeon._bw; _bd = Dungeon._bd;
            _f = _cF; _c = _cC; _deck = _cDeck; _fl = _cFl; _fd = _cFd; _ex = new Dictionary<int, List<(short, byte)>>(_extra);
            _ox = Mathf.RoundToInt(Origin.X * Blocks.Inv); _oz = Mathf.RoundToInt(Origin.Z * Blocks.Inv);
            int lo = 0, hi = 0; for (int i = 0; i < _f.Length; i++) { if (_c[i] == 0 && _f[i] == 0) continue; lo = Math.Min(lo, _f[i] - Math.Max(1, (int)_fd[i])); hi = Math.Max(hi, _c[i]); }
            MinY = Math.Max(Blocks.MinY, lo - 3); MaxY = Math.Min(Blocks.MaxY, hi + 3);
            _floor = Id(floor, "cobblestone"); _wall = Id(wall, "dark_stone"); _ceil = Id(ceil, wall); _bed = Blocks.Bedrock; _bridge = Id(bridge, "stone_bricks");
            static byte Id(string n, string d) { byte b = Blocks.Id(n); return b != 0 ? b : Blocks.Id(d); }
        }
        int Col(int x, int z, out int t) { t = -1; int bx = x - _ox, bz = z - _oz; if (bx < 0 || bz < 0 || bx >= _bw || bz >= _bd) return -1; t = bz / _tb * _gw + bx / _tb; return bz * _bw + bx; }
        public bool InBounds(int cx, int cz)
        {
            int S = Blocks.Chunk, x0 = cx * S, z0 = cz * S;
            return x0 + S > _ox - S && z0 + S > _oz - S && x0 < _ox + _bw + S && z0 < _oz + _bd + S;
        }
        public bool Protected(int x, int y, int z) { int i = Col(x, z, out int t); return i >= 0 && _g[t] && _keep[t] && (y < _f[i] || y == _deck[i]); }
        public bool KeepClear(int x, int y, int z) { int i = Col(x, z, out int t); return i >= 0 && _g[t] && _keep[t] && y >= _f[i] && y < _c[i] && y != _deck[i]; }
        public void Fill(BlockChunk c)
        {
            int S = c.S; byte water = Blocks.Water, lava = Blocks.Lava;
            for (int lz = 0; lz < S; lz++)
                for (int lx = 0; lx < S; lx++)
                {
                    int x = c.Cx * S + lx, z = c.Cz * S + lz, i = Col(x, z, out int t);
                    int tx = t >= 0 ? t % _gw : -1, tz = t >= 0 ? t / _gw : -1;
                    bool inside = i >= 0 && tx >= 1 && tz >= 1 && tx < _gw - 1 && tz < _gh - 1, floor = i >= 0 && _g[t];
                    for (int y = MinY; y < MaxY; y++)
                    {
                        byte id;
                        if (y <= MinY || y >= MaxY - 1 || (!inside && !floor)) id = _bed;
                        else if (!floor) id = _wall;
                        else
                        {
                            int f = _f[i], cc = _c[i], fd = _fd[i];
                            if (y >= cc) id = y == cc ? _ceil : _wall;
                            else if (y >= f) id = y == _deck[i] ? _bridge : (byte)0;
                            else if (fd > 0 && y >= f - fd) id = _fl[i] == 2 ? lava : water;
                            else if (y == f - 1 || (fd > 0 && y == f - fd - 1)) id = _floor;
                            else id = _wall;
                        }
                        c.Id[c.Index(lx, y, lz)] = id;
                    }
                    if (floor && _ex.TryGetValue(i, out var ex))
                        foreach (var (y, id) in ex) if (y > MinY && y < MaxY - 1 && y >= _f[i] && y < _c[i]) c.Id[c.Index(lx, y, lz)] = id;
                }
            c.Top = MaxY;
        }
    }

    // ---------------------------------------------------------------- dressing for the depth (Dress)
    /// <summary>Chains (some with a hanging brazier) from the tall vaults, a glow from chasm floors, per theme (layout.chains*).</summary>
    static void DressDepth(JsonElement th, Node3D deco, Color flame, int seed)
    {
        if (!_shaped) return;
        var rnd = new Random(seed + 313); float R() => (float)rnd.NextDouble();
        var iron = DMat(new Color(.16f, .15f, .15f), null, .5f, .75f);
        int lights = 0, maxLights = (int)DL("hangingLights", 6);
        string chasm = th.TryGetProperty("blocks", out var bt) && bt.ValueKind == JsonValueKind.Object ? JsonUtil.S(bt, "chasm", "water") : "water";
        for (int i = 1; i < _rooms.Count; i++)
        {
            var r = _rooms[i]; if (r.Kind != 0) continue;
            if (r.Ceil >= LB("chainsFrom", 2f))
            {
                int n = 2 + (r.Ceil >= LB("chainsMore", 4f) ? 2 : 0);
                for (int k = 0; k < n; k++)
                {
                    float x = (r.X + 1 + R() * Math.Max(1, r.W - 2)) * Tile, z = (r.Z + 1 + R() * Math.Max(1, r.H - 2)) * Tile; bool cage = R() < LF("cageChance", .4f);
                    int tx = Mathf.FloorToInt(x / Tile), tz = Mathf.FloorToInt(z / Tile); if (!Floor(tx, tz) || _tRoom[tz * GW + tx] != i) continue;
                    float top = CeilY(x, z), bottom = Mathf.Max(GroundY(x, z), RoomBase(r) * Blocks.Size) + 3.2f + R() * 1.2f;
                    if (r.Atrium) bottom = Mathf.Max(bottom, top - VF("chainMax", 16f));   // the well's chains hang into the void, not all the way down (and stay cheap)
                    float len = top - bottom;
                    if (len < .8f) continue;
                    deco.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .03f, BottomRadius = .03f, Height = len, RadialSegments = 5, Rings = 1 }, MaterialOverride = iron, Position = new Vector3(x, bottom + len / 2, z) });
                    for (float y = bottom + .2f; y < top; y += .45f) deco.AddChild(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = .05f, OuterRadius = .09f, Rings = 8, RingSegments = 4 }, MaterialOverride = iron, Position = new Vector3(x, y, z), Rotation = new Vector3(Mathf.Pi / 2, (y * 7f) % Mathf.Pi, 0) });
                    if (cage)
                    {   // a hanging brazier: an iron bowl on the chain's end, burning
                        deco.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = .38f, BottomRadius = .2f, Height = .32f, RadialSegments = 10, Rings = 1 }, MaterialOverride = iron, Position = new Vector3(x, bottom - .1f, z) });
                        bool on = lights < maxLights; if (on) lights++;
                        Root!.AddChild(new Torch { Position = new Vector3(x, bottom + .15f, z), Size = 1.2f, Range = DL("hangingRange", 12f), Col = flame, Energy = DL("hangingEnergy", 2.2f), Light = on });
                    }
                    else deco.AddChild(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = .12f, OuterRadius = .2f, Rings = 10, RingSegments = 4 }, MaterialOverride = iron, Position = new Vector3(x, bottom - .1f, z), Rotation = new Vector3(Mathf.Pi / 2, 0, 0) });
                }
            }
            if (r.Feat == "chasm")
            {   // the chasm floor glows: lava red-orange, water a cold green-blue
                var col = chasm == "lava" ? new Color(1f, .42f, .12f) : new Color(.35f, .75f, .85f);
                float y = (RoomBase(r) - LB("chasmDepth", 5f)) * Blocks.Size + 1f;
                Root!.AddChild(new OmniLight3D { LightColor = col, OmniRange = Mathf.Max(8f, r.FW * Tile * .55f), LightEnergy = chasm == "lava" ? 2.4f : 1.3f, ShadowEnabled = false, Position = new Vector3((r.FX + r.FW / 2f) * Tile, y, (r.FZ + .5f) * Tile) });
            }
            else if (r.Feat == "pit")
                Root!.AddChild(new OmniLight3D { LightColor = flame.Lerp(new Color(.5f, .6f, .9f), .5f), OmniRange = 7f, LightEnergy = .9f, ShadowEnabled = false, Position = new Vector3((r.FX + r.FW / 2f) * Tile, (RoomBase(r) - LB("pitDepth", 2.5f)) * Blocks.Size + 1.2f, (r.FZ + r.FH / 2f) * Tile) });
        }
    }

    /// <summary>The soft room light's colour: the theme's moods (data/dungeons.json themes.*.moods), one per room, so rooms differ.</summary>
    static Color RoomMood(JsonElement th, int room)
    {
        var warm = new Color(1f, .78f, .55f);
        if (!th.TryGetProperty("moods", out var m) || m.ValueKind != JsonValueKind.Array || m.GetArrayLength() == 0) return warm;
        var e = m[(int)(unchecked((uint)room * 2654435761u + (uint)Seed) % (uint)m.GetArrayLength())];
        return e.ValueKind == JsonValueKind.String ? Color.FromHtml(e.GetString() ?? "#ffc78c") : warm;
    }

    /// <summary>A side room, secret room or alcove: a few monsters and a chest, the secret room's chest richer, an alcove's maybe.</summary>
    static void SideContent(Room r, List<string> mobs, Func<int, int, int> ri, Func<float> rnd, int depth)
    {
        float cx = (r.Cx + .5f) * Tile, cz = (r.Cz + .5f) * Tile; int lvl = (int)_baseLvl;
        int n = ri(1, 2) + Math.Max(0, Progression.DunMobMul - 1); float chest = rnd(), roll = rnd();
        switch (r.Kind)
        {
            case 1:
                for (int k = 0; k < n; k++) { float a = k / (float)n * Mathf.Tau; Spawn(mobs[ri(0, mobs.Count - 1)], cx + Mathf.Cos(a) * 2.5f, cz + Mathf.Sin(a) * 2.5f, lvl); }
                if (chest < LF("sideChest", .8f)) MakeChest(cx, cz - 1f, depth > 1 ? 2 : 1, lvl);
                break;
            case 2: MakeChest(cx, cz, LF("secretBonus", 3f), lvl + 1, roll < .5f); break;
            case 3: if (chest < LF("alcoveChest", .6f)) MakeChest(cx, cz, LF("alcoveBonus", 1.5f), lvl, roll < .4f); break;
        }
    }
}
