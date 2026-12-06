using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The Shadow Realm as a place (data/shadow.json; 2026-12-05). The free realm shift is gone (unless freeShift): the realm a hero sees is the
/// realm of the place they stand in, so the Shadow look, the Shadow's monsters and ambushes and "creatures of the Shadow" quest kills all
/// belong to the realm zone, reached through a Shadow Portal (ShadowPortal.cs). The zone is a square far east of the lands, part of the
/// overworld (its blocks: ShadowGen.cs; its monsters: data/zones.json zones of land "shadow", built with the other camps, so the host runs
/// them and friends see them like any overworld monster; its NPCs: data/npcs.json sh_*; its quests: data/story.json arc "shade").
/// This class answers where the realm is, keeps World.Realm in step with the hero's place, lays the realm's own sky, fog and light over the
/// Shadow look, and builds the low-detail far land and the collision the monsters stand on where no blocks are loaded.
/// </summary>
public static class ShadowRealm
{
    static bool _loaded;
    static bool _freeShift, _homePacks;
    public static string Name = "The Shadow Realm", NoShiftNote = "Build a Shadow Portal to enter the Shadow Realm.";
    public static int LootDepth = 10;
    static Color _skyTop, _skyHor, _fogCol, _amb, _sun; static float _fog, _ambMul, _sunMul, _sat;
    static float _cell = 4, _sink = .25f; static int _tile = 16;

    public static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/shadow.json"); var r = doc.RootElement;
        _freeShift = r.TryGetProperty("freeShift", out var fs) && fs.ValueKind == JsonValueKind.True;
        _homePacks = r.TryGetProperty("homeShadowPacks", out var hp) && hp.ValueKind == JsonValueKind.True;
        Name = JsonUtil.S(r, "name", Name); NoShiftNote = JsonUtil.S(r, "noShiftNote", NoShiftNote);
        if (r.TryGetProperty("loot", out var lt)) LootDepth = (int)JsonUtil.F(lt, "depth", 10);
        if (r.TryGetProperty("far", out var fa)) { _cell = Mathf.Max(1f, JsonUtil.F(fa, "cell", 4)); _tile = Math.Max(4, (int)JsonUtil.F(fa, "tile", 16)); _sink = JsonUtil.F(fa, "sink", .25f); }
        var lk = r.TryGetProperty("look", out var l) ? l : default;
        Color C(string k, string d) => lk.ValueKind == JsonValueKind.Object ? Color.FromHtml(JsonUtil.S(lk, k, d)) : Color.FromHtml(d);
        float F(string k, float d) => lk.ValueKind == JsonValueKind.Object ? JsonUtil.F(lk, k, d) : d;
        _skyTop = C("skyTop", "#1a0524"); _skyHor = C("skyHorizon", "#6a1438"); _fogCol = C("fogColor", "#4a1838"); _amb = C("ambient", "#8a6a9a"); _sun = C("sun", "#ff9ac8");
        _fog = F("fog", .0075f); _ambMul = F("ambientMul", 1.1f); _sunMul = F("sunMul", .85f); _sat = F("saturation", 1.05f);
    }

    /// <summary>True: the old free R shift (data/shadow.json freeShift); false: the realm is a place reached by portal.</summary>
    public static bool FreeShift { get { Load(); return _freeShift; } }
    /// <summary>Builder: also place the old Shadow packs on the home island (only with the free shift, or when the data asks).</summary>
    public static bool HomeShadowPacks { get { Load(); return _freeShift || _homePacks; } }
    public static bool InZone(Vector3 p) => ShadowGen.Inside(p.X, p.Z);
    public static int RealmAt(Vector3 p) => InZone(p) ? 1 : 0;
    /// <summary>The realm a monster standing at p must belong to (enemies.json realm) to be awake: the place's realm, or the shifted realm with the free shift.</summary>
    public static int RealmFor(Vector3 p) => FreeShift ? World.Realm : RealmAt(p);
    /// <summary>Our own hero is in the realm (not in a dungeon or the arena).</summary>
    public static bool LocalIn => !Dungeon.Active && !Arenas.Active && Player.Instance is { } p && GodotObject.IsInstanceValid(p) && InZone(p.GlobalPosition);
    /// <summary>The loot table (data/loot.json dungeons.*) item drops use here: "shadow" in the realm, else "" (LootTables.Roll).</summary>
    public static string LootKey => LocalIn ? "shadow" : "";
    /// <summary>The place name shown on the HUD in the realm: a site (Duskwatch, the Umbral Throne...) when near one, else the realm's name.</summary>
    public static string RegionName(Vector3 p)
    {
        foreach (var s in ShadowGen.Sites) if (new Vector2(p.X - s.X, p.Z - s.Z).Length() < s.R + s.Blend) return s.Name;
        return Name;
    }
    /// <summary>R (and the forms' realm key): the realm cannot be shifted; say how to get there instead.</summary>
    public static void NoShift() => Ui.Note(NoShiftNote, new Color(.8f, .7f, 1f));

    // ---------------------------------------------------------------- the realm follows the hero's place
    static void RealmTick()
    {
        if (FreeShift) return;
        var p = Player.Instance; if (p == null || !GodotObject.IsInstanceValid(p)) return;
        int want = Dungeon.Active || Arenas.Active ? 0 : RealmAt(p.GlobalPosition);
        if (World.Realm == want) return;
        if (LoadScreen.Covering) World.ForceRealm(want); else World.Realm = want;   // (World eases RealmT and the sound mix toward it)
        Ui.Banner(want == 1 ? Name : "The Lands", want == 1 ? "the world turns violet" : "you return to the living world");
    }

    /// <summary>
    /// WorldEnv.UpdateVisuals, after the day/night, Shadow and weather look: the realm's own sky, fog and light (data/shadow.json "look"),
    /// blended by the realm blend, so it fades in and out with the realm.
    /// </summary>
    public static void Look(Godot.Environment env, ShaderMaterial sky, DirectionalLight3D sun, float realmT)
    {
        if (FreeShift || realmT <= .001f) return;
        float t = realmT;
        if (sky.GetShaderParameter("top_col").VariantType == Variant.Type.Color) sky.SetShaderParameter("top_col", ((Color)sky.GetShaderParameter("top_col")).Lerp(_skyTop, t));
        if (sky.GetShaderParameter("hor_col").VariantType == Variant.Type.Color) sky.SetShaderParameter("hor_col", ((Color)sky.GetShaderParameter("hor_col")).Lerp(_skyHor, t));
        env.FogLightColor = env.FogLightColor.Lerp(_fogCol, t);
        env.FogDensity = Mathf.Lerp(env.FogDensity, Mathf.Max(_fog, env.FogDensity), t);
        sky.SetShaderParameter("ground_col", env.FogLightColor.Lerp(_skyHor, .5f));
        env.AmbientLightColor = env.AmbientLightColor.Lerp(_amb, t); env.AmbientLightEnergy *= Mathf.Lerp(1f, _ambMul, t);
        sun.LightColor = sun.LightColor.Lerp(_sun, t); sun.LightEnergy *= Mathf.Lerp(1f, _sunMul, t);
        env.AdjustmentSaturation = Mathf.Lerp(env.AdjustmentSaturation, _sat, t);
    }

    // ---------------------------------------------------------------- the world build (Builder.BuildAll)
    /// <summary>The realm's node (realm tick, portals), its far land (not on the online server) and the collision its monsters stand on.</summary>
    public static void Build(Node3D over)
    {
        Load(); ShadowGen.Load(); ShadowPortal.Reset();
        var parent = over.GetParent() ?? Game.Root; if (parent == null) return;
        if (parent.GetNodeOrNull("ShadowRealm") is Node old) { old.Name = "ShadowRealmOld"; old.QueueFree(); }
        parent.AddChild(new ShadowRealmNode { Name = "ShadowRealm" });
        var root = new Node3D { Name = "ShadowFar" }; over.AddChild(root);
        // one height per cell over the whole square: the land's top (lava sea floor over lava), as the blocks have it
        float x0 = ShadowGen.MinX, z0 = ShadowGen.MinZ, cell = _cell;
        int n = Mathf.CeilToInt((ShadowGen.MaxX - x0) / cell), n1 = n + 1;
        var h = new float[n1 * n1]; var g = new float[n1 * n1]; var col = new Color[n1 * n1];
        var tint = new Dictionary<byte, Color>();
        Color Tint(byte id) { if (!tint.TryGetValue(id, out var c)) tint[id] = c = Blocks.Tint(Blocks.Def(id)); return c; }
        bool draw = !Net.Dedicated;
        for (int iz = 0; iz < n1; iz++)
            for (int ix = 0; ix < n1; ix++)
            {
                float x = x0 + ix * cell, z = z0 + iz * cell; var c = ShadowGen.Column(Blocks.Cell(x), Blocks.Cell(z));
                int i = iz * n1 + ix; h[i] = g[i] = Blocks.M(c.Top);
                if (!draw) continue;
                if (c.Lava) { h[i] = ShadowGen.GroundAt(x, z) + 2f * Blocks.Size; col[i] = new Color(1f, .35f, .08f, 0f); }   // the lava surface glows (alpha 0 = emissive in the shader)
                else col[i] = new Color(Tint(c.TopId) * .9f, 1f);
            }
        // collision tiles, switched off where blocks are loaded (BlockWorld cut-out), like the overworld's smooth ground
        var body = new StaticBody3D { Name = "ShadowGround", CollisionLayer = 1 }; root.AddChild(body);
        int T = _tile;
        for (int tz = 0; tz < n; tz += T)
            for (int tx = 0; tx < n; tx += T)
            {
                int m1 = T + 1; var th = new float[m1 * m1];
                for (int jz = 0; jz < m1; jz++) for (int jx = 0; jx < m1; jx++)
                {
                    int sx = Math.Min(tx + jx, n), sz = Math.Min(tz + jz, n);
                    th[jz * m1 + jx] = g[sz * n1 + sx] - _sink;
                }
                var cs = World.GridCollision(th, m1, x0 + tx * cell, z0 + tz * cell, cell); body.AddChild(cs);
                BlockWorld.RegisterGroundTile(new Rect2(x0 + tx * cell, z0 + tz * cell, T * cell, T * cell), cs);
            }
        if (!draw) return;
        // the far land: one mesh of the heights, hidden inside the loaded blocks (vox_rect) like the overworld's far ground
        var mat = new ShaderMaterial { Shader = new Shader { Code = FarShader } };
        var verts = new Vector3[n1 * n1]; var norms = new Vector3[n1 * n1]; var idx = new int[n * n * 6];
        for (int iz = 0; iz < n1; iz++)
            for (int ix = 0; ix < n1; ix++)
            {
                int i = iz * n1 + ix; verts[i] = new Vector3(x0 + ix * cell, h[i], z0 + iz * cell);
                float hl = h[iz * n1 + Math.Max(ix - 1, 0)], hr = h[iz * n1 + Math.Min(ix + 1, n)], hd = h[Math.Max(iz - 1, 0) * n1 + ix], hu = h[Math.Min(iz + 1, n) * n1 + ix];
                norms[i] = new Vector3(hl - hr, 2f * cell, hd - hu).Normalized();
            }
        int k = 0;
        for (int iz = 0; iz < n; iz++)
            for (int ix = 0; ix < n; ix++)
            {
                int a = iz * n1 + ix, b = a + 1, c = a + n1, d = c + 1;
                idx[k++] = a; idx[k++] = b; idx[k++] = c; idx[k++] = b; idx[k++] = d; idx[k++] = c;
            }
        var arr = new Godot.Collections.Array(); arr.Resize((int)Mesh.ArrayType.Max);
        arr[(int)Mesh.ArrayType.Vertex] = verts; arr[(int)Mesh.ArrayType.Normal] = norms; arr[(int)Mesh.ArrayType.Color] = col; arr[(int)Mesh.ArrayType.Index] = idx;
        var mesh = new ArrayMesh(); mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arr); mesh.SurfaceSetMaterial(0, mat);
        root.AddChild(new MeshInstance3D { Name = "ShadowLand", Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        // spires (tapered cones) and floating islands (cones point down), as instanced shapes beyond the blocks
        var sp = ShadowGen.Spires();
        if (sp.Count > 0)
        {
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = new CylinderMesh { TopRadius = .12f, BottomRadius = 1f, Height = 1f, RadialSegments = 7, Rings = 1 }, InstanceCount = sp.Count };
            for (int i = 0; i < sp.Count; i++)
            {
                var (at, r, hgt, id) = sp[i];
                mm.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(new Vector3(r, hgt, r)), at + Vector3.Up * hgt * .5f)); mm.SetInstanceColor(i, Tint(id) * .9f);
            }
            root.AddChild(new MultiMeshInstance3D { Name = "ShadowSpires", Multimesh = mm, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }
        var isl = ShadowGen.Islands();
        if (isl.Count > 0)
        {
            var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = new CylinderMesh { TopRadius = 1f, BottomRadius = .1f, Height = 1f, RadialSegments = 9, Rings = 1 }, InstanceCount = isl.Count };
            for (int i = 0; i < isl.Count; i++)
            {
                var (at, r, depth) = isl[i]; float tall = depth + 1.2f;
                mm.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(new Vector3(r, tall, r)), at + Vector3.Up * (1.2f - tall * .5f))); mm.SetInstanceColor(i, Tint(ShadowGen.Moss) * .9f);
            }
            root.AddChild(new MultiMeshInstance3D { Name = "ShadowIslands", Multimesh = mm, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }
        GD.Print($"[SHADOW] realm at {ShadowGen.Cx},{ShadowGen.Cz} r {ShadowGen.Radius}: {n1}x{n1} far samples, {sp.Count} spires, {isl.Count} islands");
    }

    const string FarShader = @"
shader_type spatial;
render_mode cull_disabled;
global uniform vec4 vox_rect;   // the loaded blocks' square: the blocks are drawn there instead
varying vec3 wp;
void vertex(){ wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }
void fragment(){
  if (wp.x > vox_rect.x && wp.z > vox_rect.y && wp.x < vox_rect.z && wp.z < vox_rect.w) discard;
  ALBEDO = COLOR.rgb; ROUGHNESS = 0.95;
  // alpha 0 marks the lava sea: the far lava matches the lava blocks (LavaLook, 2026-12-06): a deep red-orange body, brighter
  // orange seams, dark crust, slow drift; kept low so ACES and the glow keep it orange (it was colour x 2.5 and read near white)
  float lv = 1.0 - COLOR.a;
  vec2 q = wp.xz * 0.35 + vec2(TIME * 0.05, TIME * 0.03);
  float n1 = sin(q.x * 1.7 + sin(q.y * 1.3)) * sin(q.y * 1.9 + sin(q.x * 1.1 + TIME * 0.2));
  float seam = 1.0 - smoothstep(0.0, 0.22, abs(n1));
  float crust = smoothstep(0.25, 0.7, sin(q.x * 0.6 - TIME * 0.04) * sin(q.y * 0.7) * 0.5 + 0.5) * (1.0 - seam);
  vec3 hot = mix(vec3(0.69, 0.05, 0.004) * 1.3, vec3(1.0, 0.43, 0.025) * 2.2, seam);
  ALBEDO = mix(COLOR.rgb, mix(vec3(0.24, 0.05, 0.01), vec3(0.03, 0.012, 0.008), crust), lv);
  EMISSION = hot * (1.0 - crust * 0.85) * lv;
}";

    /// <summary>The node that runs the realm each frame: World.Realm follows the hero's place, and the portals (ShadowPortal.Tick).</summary>
    internal static void Tick(float dt) { RealmTick(); ShadowPortal.Tick(dt); }
}

/// <summary>Ticks the Shadow Realm (a child of the World, so it runs in dungeons too and leaves with the world).</summary>
public partial class ShadowRealmNode : Node
{
    public override void _Process(double delta) { if (Ui.InGame) ShadowRealm.Tick((float)delta); }
    public override void _ExitTree() => ShadowPortal.ClearVisuals();
}
