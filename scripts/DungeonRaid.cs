using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The lairs of the raid bosses of data/raids.json (Raids.cs, EnemyRaid.cs): the raid lair layout of DungeonLair.cs (an entry hall,
/// a haunted hall, passages and a kilometre-wide great chamber) dressed in the boss's land: a flooded chapel of broken pillars,
/// a sunken throne of sandstone obelisks, a molten crown of basalt spires and lava, a hall of ice crystals, a rotten heartwood of
/// twisted trees. The halls hold the land's monsters at the raid's level (the land's zone, Raids.RaidDef.Level).
/// </summary>
public static partial class Dungeon
{
    static void RaidLairBuild(JsonElement th, int bossRoom, Raids.RaidDef rd)
    {
        _baseLvl = Math.Max(_baseLvl, rd.Level - Progression.DunBoss);   // the land sets the floor's level (the same on every machine)
        var r = _rooms[bossRoom]; float cx = (r.Cx + .5f) * Tile, cz = (r.Cz + .5f) * Tile;
        RaidDecor(r, rd);
        var rnd = new Random(Seed + 313);
        for (int i = 1; i < _rooms.Count; i++) if (i != bossRoom) { RaidHallDecor(_rooms[i], i, rd); var h = _rooms[i]; for (int k = 0; k < rd.HallCount; k++) RaidMob(new Vector3((h.X + 1.5f + (float)rnd.NextDouble() * (h.W - 3)) * Tile, .4f, (h.Z + 1.5f + (float)rnd.NextDouble() * (h.H - 3)) * Tile), rd, rnd); }
        // the passages: a group every ~80 m
        int step = 0, every = 10;
        for (int z = 0; z < GH; z++) for (int x = 0; x < GW; x++)
        {
            if (!Floor(x, z) || _rooms.Exists(rm => x >= rm.X - 1 && x <= rm.X + rm.W && z >= rm.Z - 1 && z <= rm.Z + rm.H)) continue;
            if (step++ % every != every / 2) continue;
            for (int k = 0; k < rd.Passage; k++) RaidMob(new Vector3((x + .2f + (float)rnd.NextDouble() * .6f) * Tile, .4f, (z + .2f + (float)rnd.NextDouble() * .6f) * Tile), rd, rnd);
        }
        // the rim of the great chamber (the fighting ground stays clear)
        for (int t = 0, made = 0; t < 1200 && made < rd.Chamber; t++)
        {
            float x = (r.X + 2 + (float)rnd.NextDouble() * (r.W - 4)) * Tile, z = (r.Z + 2 + (float)rnd.NextDouble() * (r.H - 4)) * Tile;
            if (new Vector2(x - cx, z - cz).Length() < 200f) continue;
            for (int k = 0; k < 3 && made < rd.Chamber; k++, made++) RaidMob(new Vector3(x + k * 2.5f, .4f, z + (k % 2) * 1.8f), rd, rnd);
        }
        // the boss: no rolled upgrades or gear tier (they read the challengers, EnemyRaid.cs)
        var e = new Enemy { Type = rd.Id, Level = (int)_baseLvl + Progression.DunBoss, FromDungeon = true, NoLeash = true, AnyRealm = true, Position = new Vector3(cx, 0.4f, cz) };
        LairIntroDone = false;
        if (Inst != 0) { e.NetIdx = NetList.Count; e.Puppet = Owner != Net.MyId; NetList.Add(e); }
        Root!.AddChild(e); _boss = e;
    }

    /// <summary>One of the land's monsters at the raid's level (a spread of -2..+2), now and then an elite: higher, tougher, named.</summary>
    static void RaidMob(Vector3 at, Raids.RaidDef rd, Random rnd)
    {
        if (rd.Hall.Count == 0) return;
        string type = rd.Hall[rnd.Next(rd.Hall.Count)]; int lvl = (int)_baseLvl + rnd.Next(-2, 3); bool elite = rnd.NextDouble() < .06;
        if (elite) lvl = (int)_baseLvl + 5 + rnd.Next(0, 3);
        var e = Spawn(type, at.X, at.Z, Math.Max(1, lvl));
        if (elite) { e.Leader = true; e.Prefix = "Elite "; e.TierHp *= 1.6f; e.TierDmg *= 1.25f; }
    }

    static StandardMaterial3D RGlow(Color c, float e) => new() { AlbedoColor = c, EmissionEnabled = true, Emission = c, EmissionEnergyMultiplier = e, Roughness = .6f };

    /// <summary>One landmark of the lair's style: a broken chapel pillar, an obelisk, a basalt spire, an ice crystal cluster or a twisted tree.</summary>
    static void RaidFeature(Node3D deco, string style, Vector3 p, float h, float w, Material body, Material accent, Material hot, Func<float> R)
    {
        void Put(Mesh m, Material mt, Vector3 q, Vector3? rot = null, Vector3? scl = null) => deco.AddChild(new MeshInstance3D { Mesh = m, MaterialOverride = mt, Position = q, Rotation = rot ?? Vector3.Zero, Scale = scl ?? Vector3.One });
        switch (style)
        {
            case "water":
            {
                // a broken chapel pillar, its capital fallen beside it; a candle glow where the top broke
                float rad = .5f + w * .12f, ht = h * (.5f + R() * .5f);
                Put(new CylinderMesh { TopRadius = rad * .92f, BottomRadius = rad, Height = ht, RadialSegments = 12 }, body, p + Vector3.Up * ht / 2);
                Put(new CylinderMesh { TopRadius = rad * 1.4f, BottomRadius = rad * 1.4f, Height = rad * .6f, RadialSegments = 12 }, body, p + Vector3.Up * rad * .3f);
                if (R() < .6f) Put(new BoxMesh { Size = new Vector3(rad * 2.6f, rad * 1.1f, rad * 2.6f) }, body, p + new Vector3(rad * 3f, rad * .4f, R() * 2f), new Vector3(R() * .5f, R() * 2f, .3f));
                Put(new SphereMesh { Radius = rad * .35f, Height = rad * .7f, RadialSegments = 8, Rings = 4 }, hot, p + Vector3.Up * (ht + rad * .2f));
                break;
            }
            case "sand":
            {
                // a sandstone obelisk with a gilded cap, leaning a little in the drifts
                float s = .6f + w * .15f, lean = (R() - .5f) * .14f;
                Put(new BoxMesh { Size = new Vector3(s, h, s) }, body, p + Vector3.Up * h / 2, new Vector3(lean, R() * 3f, lean * .5f));
                Put(new PrismMesh { Size = new Vector3(s * 1.05f, s * 1.3f, s * 1.05f) }, hot, p + new Vector3(Mathf.Sin(lean * .5f) * h, h + s * .6f, -Mathf.Sin(lean) * h), new Vector3(lean, 0, lean * .5f));
                Put(new SphereMesh { Radius = s * 2.5f, Height = s * 1.2f, RadialSegments = 12, Rings = 4, IsHemisphere = true }, body, p, null, new Vector3(1, .4f, 1));
                break;
            }
            case "fire":
            {
                // a basalt spire with a molten seam glowing round its foot
                float br = .8f + w * .25f;
                Put(new CylinderMesh { TopRadius = .05f, BottomRadius = br, Height = h, RadialSegments = 7 }, body, p + Vector3.Up * h / 2, new Vector3((R() - .5f) * .15f, R() * 3f, (R() - .5f) * .15f));
                Put(new CylinderMesh { TopRadius = br * 1.05f, BottomRadius = br * 1.15f, Height = .35f, RadialSegments = 7 }, hot, p + Vector3.Up * .6f);
                if (R() < .5f) Put(new CylinderMesh { TopRadius = .05f, BottomRadius = br * .5f, Height = h * .5f, RadialSegments = 6 }, body, p + new Vector3(br * 1.3f, h * .25f, 0), new Vector3(0, 0, -.3f));
                break;
            }
            case "ice":
            {
                // a cluster of ice crystals, tilted every way
                int n = 3 + (int)(R() * 3);
                for (int i = 0; i < n; i++)
                {
                    float ch = h * (.4f + R() * .6f), cr = .4f + w * .12f * (.6f + R() * .6f), a = R() * Mathf.Tau, tilt = R() * .45f;
                    var off = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * cr * 1.2f * (i == 0 ? 0 : 1);
                    Put(new CylinderMesh { TopRadius = 0, BottomRadius = cr, Height = ch, RadialSegments = 6 }, i == 0 ? hot : body, p + off + Vector3.Up * ch * .45f, new Vector3(Mathf.Sin(a) * tilt, 0, -Mathf.Cos(a) * tilt));
                }
                break;
            }
            default:
            {
                // a twisted, rotting tree: a leaning trunk, a heavy crown and glowing rot-fruit
                float tr = .5f + w * .15f, lean = (R() - .5f) * .3f;
                Put(new CylinderMesh { TopRadius = tr * .6f, BottomRadius = tr, Height = h, RadialSegments = 9 }, body, p + Vector3.Up * h / 2, new Vector3(lean, 0, lean * .5f));
                var top = p + new Vector3(Mathf.Sin(lean * .5f) * h * .5f, h, -Mathf.Sin(lean) * h * .5f);
                for (int i = 0; i < 3; i++) Put(new SphereMesh { Radius = w * (.5f + R() * .4f), Height = w * .8f, RadialSegments = 10, Rings = 5 }, accent, top + new Vector3((R() - .5f) * w, (R() - .3f) * w * .4f, (R() - .5f) * w));
                for (int i = 0; i < 4; i++) Put(new SphereMesh { Radius = .25f + w * .03f, Height = .5f + w * .06f, RadialSegments = 8, Rings = 4 }, hot, top + new Vector3((R() - .5f) * w * 1.4f, -w * .3f, (R() - .5f) * w * 1.4f));
                break;
            }
        }
    }

    /// <summary>The lair's materials: the landmark body, the accent and the glow.</summary>
    static (StandardMaterial3D body, StandardMaterial3D accent, StandardMaterial3D hot) RaidMats(Raids.RaidDef rd)
    {
        StandardMaterial3D body = rd.Decor switch
        {
            "water" => Gfx.Tex(DMat(new Color(.72f, .76f, .78f)), "stone", 2f),
            "sand" => Gfx.Tex(DMat(new Color(.86f, .72f, .5f)), "stone", 2.4f),
            "fire" => Gfx.Tex(DMat(new Color(.16f, .12f, .12f)), "rock", 2f),
            "ice" => new StandardMaterial3D { AlbedoColor = new Color(.72f, .9f, 1f, .82f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = .08f, Metallic = .1f, EmissionEnabled = true, Emission = new Color(.3f, .6f, .9f), EmissionEnergyMultiplier = .6f, RimEnabled = true, Rim = 1f },
            _ => Gfx.Tex(DMat(new Color(.3f, .22f, .15f)), "grain", 1.4f),
        };
        var accent = rd.Decor == "wood" ? RGlow(new Color(.18f, .3f, .14f), .25f) : RGlow(rd.Color, .9f);
        return (body, accent, RGlow(rd.Glow, 2.2f));
    }

    /// <summary>
    /// The great chamber in the raid's style: a ring of colossal landmarks round the fighting ground, a forest of them through the
    /// rest, pools of the land's liquid (water, sand drifts, lava, ice, moss), the air of the land, and its light.
    /// </summary>
    static void RaidDecor(Room r, Raids.RaidDef rd)
    {
        var rnd = new Random(Seed + 31); float R() => (float)rnd.NextDouble();
        var deco = new Node3D { Name = "RaidDecor" }; Root!.AddChild(deco);
        var (body, accent, hot) = RaidMats(rd); string st = rd.Decor;
        float x0 = r.X * Tile, z0 = r.Z * Tile, x1 = (r.X + r.W) * Tile, z1 = (r.Z + r.H) * Tile, cx = (x0 + x1) / 2, cz = (z0 + z1) / 2;
        bool Open(Vector3 p, float pad) => new Vector2(p.X - cx, p.Z - cz).Length() < 130f + pad || (Mathf.Abs(p.X - cx) < 45f + pad && p.Z > cz);
        Vector3 Spot(float edge) => new(x0 + edge + R() * (x1 - x0 - 2 * edge), 0, z0 + edge + R() * (z1 - z0 - 2 * edge));
        int lights = 0;
        for (int i = 0; i < 18; i++)
        {
            float a = i / 18f * Mathf.Tau + R() * .1f; var p = new Vector3(cx + Mathf.Cos(a) * (150f + R() * 25f), 0, cz + Mathf.Sin(a) * (150f + R() * 25f));
            if (Open(p, -20f)) continue; RaidFeature(deco, st, p, 26f + R() * 12f, 9f + R() * 5f, body, accent, hot, R);
            if (lights++ < 18) Root.AddChild(new OmniLight3D { Position = p + Vector3.Up * 12f, LightColor = rd.Glow, OmniRange = 40f, LightEnergy = 1.3f, ShadowEnabled = false });
        }
        for (int i = 0, made = 0; i < 900 && made < 160; i++) { var p = Spot(12f); if (Open(p, 20f)) continue; RaidFeature(deco, st, p, 8f + R() * 20f, 3f + R() * 7f, body, accent, hot, R); made++; }
        // pools of the land's liquid (sand: drifts)
        var liquid = st switch { "water" => new Color(.2f, .55f, .6f), "fire" => new Color(1f, .42f, .1f), "ice" => new Color(.75f, .9f, 1f), "wood" => new Color(.3f, .55f, .2f), _ => rd.Color };
        var pool = new ShaderMaterial { Shader = new Shader { Code = @"shader_type spatial;
render_mode cull_disabled;
uniform vec4 col : source_color = vec4(.35, .9, .25, 1.0);
uniform float glow = 1.0;
void vertex() { VERTEX.y += sin(TIME * 1.2 + VERTEX.x * 1.3 + VERTEX.z * .9) * .03; }
void fragment() {
	float w = sin(TIME * 1.6 + UV.x * 18.0) * sin(TIME * 1.1 + UV.y * 15.0);
	ALBEDO = col.rgb * (.55 + .25 * w); EMISSION = col.rgb * glow * (.7 + .4 * w); ROUGHNESS = .12; METALLIC = .1;
}" } };
        pool.SetShaderParameter("col", liquid); pool.SetShaderParameter("glow", st switch { "fire" => 2.6f, "ice" => .35f, "water" => .6f, _ => .8f });
        for (int i = 0, made = 0; i < 400 && made < 40; i++)
        {
            var p = Spot(30f); p.Y = .04f; if (Open(p, 15f)) continue; made++; float pr = 6f + R() * 20f;
            if (st == "sand") { deco.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = pr, Height = pr, RadialSegments = 16, Rings = 6, IsHemisphere = true }, MaterialOverride = body, Position = p, Scale = new Vector3(1, .12f, .6f + R() * .6f) }); continue; }
            deco.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = pr, BottomRadius = pr, Height = .08f, RadialSegments = 32 }, MaterialOverride = pool, Position = p, Scale = new Vector3(1, 1, .6f + R() * .6f) });
            if (lights < 60 && made % 2 == 0 && st != "ice") { lights++; Root.AddChild(new OmniLight3D { Position = p + Vector3.Up * 2f, LightColor = liquid, OmniRange = pr * 3f, LightEnergy = st == "fire" ? 1.6f : .9f, ShadowEnabled = false }); }
        }
        Gfx.MergeChildren(deco);
        // the land's air over the whole chamber: snow, embers, sand, spores or drifting droplets
        var (grav, vel) = st switch { "ice" => (new Vector3(.3f, -1.2f, 0), .3f), "fire" => (new Vector3(0, 1f, 0), .8f), "sand" => (new Vector3(2.5f, -.1f, .6f), 1.5f), _ => (new Vector3(0, .15f, 0), .3f) };
        Root.AddChild(new GpuParticles3D
        {
            Position = new Vector3(cx, 14f, cz), Amount = 900, Lifetime = 9f, VisibilityAabb = new Aabb(new Vector3(-560, -20, -520), new Vector3(1120, 60, 1040)),
            ProcessMaterial = new ParticleProcessMaterial { EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3((x1 - x0) / 2, 12, (z1 - z0) / 2), Direction = Vector3.Up, Spread = 180, InitialVelocityMin = 0, InitialVelocityMax = vel, Gravity = grav, ScaleMin = .6f, ScaleMax = 1.6f },
            DrawPass1 = new SphereMesh { Radius = .08f, Height = .16f, RadialSegments = 5, Rings = 3, Material = new StandardMaterial3D { AlbedoColor = rd.Glow, EmissionEnabled = true, Emission = rd.Glow, EmissionEnergyMultiplier = st == "fire" ? 3f : 1.2f, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded } },
        });
        // the haze of light: an even wash over the fighting ground and the vault, and a shadowless fill (see LairDecor: a sealed cave has no GI)
        Root.AddChild(new OmniLight3D { Position = new Vector3(cx, WallH - 6, cz), LightColor = rd.Glow.Lerp(Colors.White, .3f), OmniRange = 260f, OmniAttenuation = .2f, LightEnergy = .9f, ShadowEnabled = false });
        foreach (var (dx, dz) in new[] { (-350f, -300f), (350f, -300f), (-350f, 300f), (350f, 300f) })
            Root.AddChild(new OmniLight3D { Position = new Vector3(cx + dx, WallH - 8, cz + dz), LightColor = rd.Color.Lerp(Colors.White, .4f), OmniRange = 300f, OmniAttenuation = .2f, LightEnergy = .5f, ShadowEnabled = false });
        Root.AddChild(new DirectionalLight3D { Name = "LairFill", LightColor = rd.Glow.Lerp(Colors.White, .5f), LightEnergy = Tune.F("raid.lairFill", .4f), ShadowEnabled = false, Rotation = new Vector3(-1.05f, .5f, 0), SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly });
    }

    /// <summary>The halls before the chamber: landmarks along the walls, one pool and a few lights in the raid's colours.</summary>
    static void RaidHallDecor(Room h, int hall, Raids.RaidDef rd)
    {
        var rnd = new Random(Seed + 57 * hall); float R() => (float)rnd.NextDouble();
        var deco = new Node3D { Name = "RaidHall" + hall }; Root!.AddChild(deco);
        var (body, accent, hot) = RaidMats(rd);
        float x0 = h.X * Tile, z0 = h.Z * Tile, x1 = (h.X + h.W) * Tile, z1 = (h.Z + h.H) * Tile;
        for (int i = 0; i < 14; i++)
        {
            bool alongX = R() < .5f; float u = R(), side = R() < .5f ? 3f : -3f;
            var p = alongX ? new Vector3(x0 + 4 + u * (x1 - x0 - 8), 0, side > 0 ? z0 + 3 + R() * 4 : z1 - 3 - R() * 4) : new Vector3(side > 0 ? x0 + 3 + R() * 4 : x1 - 3 - R() * 4, 0, z0 + 4 + u * (z1 - z0 - 8));
            RaidFeature(deco, rd.Decor, p, 4f + R() * 8f, 1.5f + R() * 2.5f, body, accent, hot, R);
            if (i % 4 == 0) Root.AddChild(new OmniLight3D { Position = p + Vector3.Up * 5f, LightColor = rd.Glow, OmniRange = 18f, LightEnergy = 1.3f, ShadowEnabled = false });
        }
        Gfx.MergeChildren(deco);
        var c = new Vector3((x0 + x1) / 2, 6f, (z0 + z1) / 2);
        Root.AddChild(new OmniLight3D { Position = c, LightColor = rd.Glow.Lerp(Colors.White, .4f), OmniRange = 70f, OmniAttenuation = .4f, LightEnergy = 1f, ShadowEnabled = false });
    }
}
