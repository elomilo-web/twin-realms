using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The raid bosses beyond Scarletta (data/raids.json): one in each far land, each with its own lair (a raid lair, DungeonLair.cs /
/// DungeonRaid.cs), story, brain (EnemyRaid.cs), title with a passive (Titles.cs) and pair of wings with an ability (Wings.cs).
/// The raid's level comes from its land's zone (data/zones.json maxLvl + levelAdd), so later lands hold stronger bosses.
/// </summary>
public static class Raids
{
    public sealed class RaidDef
    {
        public string Id = "", Name = "", Short = "", Epithet = "", Lair = "", Land = "", Near = "", Zone = "", Story = "", Quote = "";
        public string DmgType = "physical", Status = "", CircleStatus = "", Lines = "", Circles = "", Mark = "", Special = "", SpecialName = "", Phase = "", PhaseName = "", Adds = "", Decor = "water";
        public float Dist = 70, Power = 1, GapDmg = .03f; public int LevelAdd = 2, Bars, HallCount = 30, Passage = 4, Chamber = 30; public bool BossWings;
        public Color Color = Colors.White, Glow = Colors.White, Dark = Colors.Black;
        public List<string> Hall = new();
        // the title it drops
        public string TitleId = "", TitleName = "", Passive = "", PassiveName = "", PassiveText = ""; public Dictionary<string, float> TitleMods = new();
        // the wings in its chest
        public string WingKind = "", WingName = "", WingAbility = ""; public Color WingFeather = Colors.White, WingEdge = Colors.White; public float WingSpeed = 1, WingDrain = 1;
        /// <summary>The raid's level: its zone's highest level plus levelAdd (data/zones.json).</summary>
        public int Level { get { Zones.Load(); var z = Zones.All.Find(q => q.Id == Zone); return (z?.MaxLvl ?? 20) + LevelAdd; } }
    }

    static readonly Dictionary<string, RaidDef> _all = new(); static readonly List<RaidDef> _list = new(); static bool _loaded;
    public static IReadOnlyList<RaidDef> All { get { Load(); return _list; } }
    public static RaidDef? Get(string? id) { Load(); return id != null && _all.TryGetValue(id, out var r) ? r : null; }
    public static bool Has(string? id) => Get(id) != null;

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        if (!FileAccess.FileExists("res://data/raids.json")) return;
        using var doc = JsonUtil.Load("res://data/raids.json");
        if (!doc.RootElement.TryGetProperty("raids", out var rs)) return;
        static string S(JsonElement e, string k, string d = "") => JsonUtil.S(e, k, d);
        static float F(JsonElement e, string k, float d) => JsonUtil.F(e, k, d);
        static Color C(JsonElement e, string k, string d) { var s = S(e, k, d); return Color.FromHtml(s); }
        foreach (var p in rs.EnumerateObject())
        {
            var e = p.Value; if (e.ValueKind != JsonValueKind.Object) continue;
            var r = new RaidDef
            {
                Id = p.Name, Name = S(e, "name", p.Name), Short = S(e, "short", p.Name.ToUpperInvariant()), Epithet = S(e, "epithet"), Lair = S(e, "lair", "Raid Lair"),
                Land = S(e, "land"), Near = S(e, "near"), Zone = S(e, "zone"), Story = S(e, "story"), Quote = S(e, "quote"),
                DmgType = S(e, "dmgType", "physical"), Status = S(e, "status"), CircleStatus = S(e, "circleStatus"), Lines = S(e, "lines", "Lines"), Circles = S(e, "circles", "Circles"),
                Mark = S(e, "mark", "Mark"), Special = S(e, "special"), SpecialName = S(e, "specialName"), Phase = S(e, "phase"), PhaseName = S(e, "phaseName"), Adds = S(e, "adds"), Decor = S(e, "decor", "water"),
                Dist = F(e, "dist", 70), Power = F(e, "power", 1), GapDmg = F(e, "gapDmg", .03f), LevelAdd = (int)F(e, "levelAdd", 2), Bars = (int)F(e, "bars", 0),
                HallCount = (int)F(e, "hallCount", 30), Passage = (int)F(e, "passage", 4), Chamber = (int)F(e, "chamber", 30),
                BossWings = e.TryGetProperty("bossWings", out var bw) && bw.ValueKind == JsonValueKind.True,
                Color = C(e, "color", "ffffff"), Glow = C(e, "glow", "ffffff"), Dark = C(e, "dark", "202020"),
            };
            if (e.TryGetProperty("hall", out var h) && h.ValueKind == JsonValueKind.Array) foreach (var x in h.EnumerateArray()) if (x.GetString() is { } t) r.Hall.Add(t);
            if (e.TryGetProperty("title", out var tt) && tt.ValueKind == JsonValueKind.Object)
            {
                r.TitleId = S(tt, "id", p.Name + "Title"); r.TitleName = S(tt, "name", r.TitleId); r.Passive = S(tt, "passive"); r.PassiveName = S(tt, "passiveName"); r.PassiveText = S(tt, "passiveText");
                if (tt.TryGetProperty("mods", out var m) && m.ValueKind == JsonValueKind.Object) foreach (var kv in m.EnumerateObject()) if (kv.Value.ValueKind == JsonValueKind.Number) r.TitleMods[kv.Name] = kv.Value.GetSingle();
            }
            if (e.TryGetProperty("wings", out var w) && w.ValueKind == JsonValueKind.Object)
            {
                r.WingKind = S(w, "kind", p.Name); r.WingName = S(w, "name", "Wings"); r.WingAbility = S(w, "ability");
                r.WingFeather = C(w, "feather", "ffffff"); r.WingEdge = C(w, "edge", "ffffff"); r.WingSpeed = F(w, "speedMul", 1); r.WingDrain = F(w, "drainMul", 1);
            }
            _all[r.Id] = r; _list.Add(r);
        }
    }

    /// <summary>The raid whose wings are of this kind ("" = Golden Wings, none).</summary>
    public static RaidDef? ByWing(string? kind) { if (string.IsNullOrEmpty(kind)) return null; foreach (var r in All) if (r.WingKind == kind) return r; return null; }
    /// <summary>The raid whose title this is.</summary>
    public static RaidDef? ByTitle(string? id) { if (string.IsNullOrEmpty(id)) return null; foreach (var r in All) if (r.TitleId == id) return r; return null; }

    // ---------------------------------------------------------------- the shrines (Lands.Build)
    static readonly Dictionary<string, Vector3> _gates = new();
    /// <summary>Where the raid's shrine stands (world), or null before the lands are built.</summary>
    public static Vector3? GateAt(string id) => _gates.TryGetValue(id, out var p) ? p : null;

    /// <summary>
    /// The shrine spot near a land's place: dist metres out, on the driest, flattest side (the same on every machine: heights are static).
    /// </summary>
    public static Vector3 Spot(RaidDef r, float px, float pz)
    {
        float best = -1e9f; var at = new Vector2(px + r.Dist, pz);
        // 2026-12-06 (bot doors phase: the Pyrrhax shrine, 70 m from its place, stood inside the next town's buildings, walled in; the owner
        // could not enter it): never in a town or on another place. Farther out (x1.5, x2) when every side at the set distance is taken
        var avoid = new List<(float x, float z, float r)>();
        foreach (var t in TownZones.All) avoid.Add((t.X, t.Z, t.R + 18f));
        foreach (var L in Lands.All) foreach (var q in L.Places) if (Mathf.Abs(q.X - px) > .5f || Mathf.Abs(q.Z - pz) > .5f) avoid.Add((q.X, q.Z, q.R + 18f));
        bool Taken(float x, float z) { foreach (var c in avoid) if ((x - c.x) * (x - c.x) + (z - c.z) * (z - c.z) < c.r * c.r) return true; return false; }
        foreach (float mul in new[] { 1f, 1.5f, 2f })
        {
            float dist = r.Dist * mul;
            for (int i = 0; i < 16; i++)
            {
                float a = i / 16f * Mathf.Tau, x = px + Mathf.Cos(a) * dist, z = pz + Mathf.Sin(a) * dist, h = Lands.GroundAt(x, z), wl = Lands.WaterAt(x, z);
                if (Taken(x, z)) continue;
                float sl = Mathf.Abs(Lands.GroundAt(x + 4, z) - Lands.GroundAt(x - 4, z)) + Mathf.Abs(Lands.GroundAt(x, z + 4) - Lands.GroundAt(x, z - 4));
                float score = (float.IsNaN(wl) || h > wl + 1f ? 10f : -50f) - sl * 3f - Mathf.Abs(h - 12f) * .05f;
                if (score > best) { best = score; at = new Vector2(x, z); }
            }
            if (best > -1e9f) break;
        }
        return new Vector3(at.X, Lands.GroundAt(at.X, at.Y), at.Y);
    }

    /// <summary>Builds the raid shrine: a raised dais in the boss's colours, a ring of pillars, the gate, and a story stone.</summary>
    public static void BuildGate(RaidDef r, Vector3 at, Node3D parent)
    {
        _gates[r.Id] = at;
        // 2026-12-06 (the owner: "cannot enter other dungeons now"; bot doors phase: at the Pyrrhax shrine the gate was looked at from 1.4 m
        // but 'blocked': block-world ground stood up through the dais, between the hero's head and the gate). The block ground under the
        // shrine and its steps is levelled just under the dais (its top stands 0.6-1.6 m over it) and cleared high above, like a landmark's
        if (Structures.On)
        {
            var pad = new Blueprint(); pad.PadBox(-9, -9, 9, 13, 255, Blocks.Dirt, 14);
            Structures.Place(pad, Mathf.RoundToInt(at.X), Structures.Floor(at.Y), Mathf.RoundToInt(at.Z));
        }
        var g = new Node3D { Name = "Raid_" + r.Id, Position = at }; parent.AddChild(g);
        var stone = World.Mat(r.Dark.Lightened(.35f), null, 1f); Gfx.Tex(stone, "stone", 2.6f);
        var glow = new StandardMaterial3D { AlbedoColor = r.Color, EmissionEnabled = true, Emission = r.Glow, EmissionEnergyMultiplier = 1.8f };
        Builder.Solid(g, new Vector3(16, 1.6f, 16), new Vector3(0, .3f, 0), stone);   // the dais sits a little into the ground so slopes do not float it
        Builder.Solid(g, new Vector3(6, 1.2f, 4), new Vector3(0, .6f, 9.6f), stone);    // the steps up
        for (int i = 0; i < 8; i++)
        {
            float a = i / 8f * Mathf.Tau, h = i % 2 == 0 ? 7f : 5f; var p = new Vector3(Mathf.Cos(a) * 6.6f, 1.1f + h / 2, Mathf.Sin(a) * 6.6f);
            Builder.Solid(g, new Vector3(.9f, h, .9f), p, stone);
            g.AddChild(new MeshInstance3D { Mesh = new PrismMesh { Size = new Vector3(.9f, 1.1f, .9f) }, MaterialOverride = glow, Position = p + Vector3.Up * (h / 2 + .55f) });
        }
        Kit.Add(g, "kit/dungeon/portal_ring", new Vector3(0, 1.1f, 0), 0, 1.5f, false);
        g.AddChild(new LairGate { Key = r.Id, Position = new Vector3(0, 1.2f, 0) });
        g.AddChild(new OmniLight3D { Position = new Vector3(0, 3.5f, 0), LightColor = r.Glow, OmniRange = 14f, LightEnergy = 2f, ShadowEnabled = false });
        var mote = new StandardMaterial3D { AlbedoColor = r.Glow, EmissionEnabled = true, Emission = r.Glow, EmissionEnergyMultiplier = 2f, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
        g.AddChild(new GpuParticles3D { Position = new Vector3(0, 2.5f, 0), Amount = 30, Lifetime = 2.6f, ProcessMaterial = new ParticleProcessMaterial { EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere, EmissionSphereRadius = 2.2f, Direction = Vector3.Up, Spread = 50, InitialVelocityMin = .3f, InitialVelocityMax = .9f, Gravity = new Vector3(0, .2f, 0) }, DrawPass1 = new SphereMesh { Radius = .07f, Height = .14f, RadialSegments = 6, Rings = 3, Material = mote } });
        g.AddChild(new Label3D { Text = r.Lair + "\n" + r.Name + $"  (raid, level {r.Level})", FontSize = 64, OutlineSize = 14, PixelSize = .012f, Modulate = r.Glow, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Position = new Vector3(0, 9.5f, 0), VisibilityRangeEnd = 140f, NoDepthTest = false });
        // the story stone beside the steps: read it standing close, or use it to hear it
        g.AddChild(new RaidLoreStone { R = r, Position = new Vector3(5.2f, 1.1f, 9.2f) });
    }
}

/// <summary>A carved stone beside a raid shrine: the boss's story, readable up close (and told in the notes when used).</summary>
public partial class RaidLoreStone : Node3D, IInteractable
{
    public Raids.RaidDef R = null!; Label3D? _text; double _told = -99;
    public string Prompt => "Read the stone: " + R.Name;
    public bool CanInteract => true;
    public override void _Ready()
    {
        AddToGroup("interact");
        var stone = World.Mat(R.Dark.Lightened(.2f), null, 1f); Gfx.Tex(stone, "rock", 2f);
        AddChild(new MeshInstance3D { Mesh = Gfx.Lumpy(new BoxMesh { Size = new Vector3(1.8f, 2.6f, .5f), SubdivideWidth = 2, SubdivideHeight = 4 }, .08f, 1.2f, 7), MaterialOverride = stone, Position = new Vector3(0, 1.3f, 0) });
        AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1.2f, .08f, .52f) }, MaterialOverride = new StandardMaterial3D { AlbedoColor = R.Color, EmissionEnabled = true, Emission = R.Glow, EmissionEnergyMultiplier = 1.5f }, Position = new Vector3(0, 2.2f, 0) });
        _text = new Label3D { Text = R.Name + "\n\n" + R.Story, Width = 900, AutowrapMode = TextServer.AutowrapMode.WordSmart, FontSize = 30, OutlineSize = 8, PixelSize = .004f, Modulate = new Color(1f, .97f, .9f), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Position = new Vector3(0, 3.6f, 0), Visible = false };
        AddChild(_text);
    }
    public override void _Process(double delta)
    {
        if (_text == null || Player.Instance is not { } p) return;
        _text.Visible = p.GlobalPosition.DistanceTo(GlobalPosition) < 9f;
    }
    public void Interact()
    {
        if (Game.PlayTime - _told < 4) return; _told = Game.PlayTime;
        Ui.Banner(R.Name, R.Lair); Ui.Note(R.Story, R.Glow); Ui.Note($"\"{R.Quote}\"", R.Color);
        Ui.Note($"Raid level {R.Level}. The reward: the title {R.TitleName} ({R.PassiveName}) and {R.WingName}.", new Color(1f, .9f, .6f));
        Sfx.Play("click");
    }
}
