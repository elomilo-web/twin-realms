using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;

namespace TwinRealms;

/// <summary>
/// Scenery light bot: godot --path . -- --scenery-shots   (tools/scenery.ps1). A fresh offline world (the same start as the dev capture),
/// six fixed viewpoints (open grassland, forest, the home town, a lake shore, a mountain, the hero close up), each photographed at eight times
/// of day with the HUD hidden: bot_out/scenery/&lt;time&gt;_&lt;view&gt;.png, a contact sheet per time (sheet_&lt;time&gt;.png, views in VIEWS order,
/// 3 x 2) and report.txt with numbers per picture, so the light can be judged by eye and by number (owner, 2026-12-05: "the sun light is too
/// white ... observe the scenery at different times of day and night to adjust colours and contrast"). Quiet: the window never takes the
/// mouse or focus (tools/scenery.ps1 adds an unfocusable on-screen window), the clock stands still, no rain, Light realm.
/// </summary>
public partial class SceneryShots : Node
{
    public static bool Wanted() => OS.GetCmdlineUserArgs().Contains("--scenery-shots");
    /// <summary>Times of day (0 midnight, .25 sunrise, .5 noon, .75 sunset): the keys of data/lighting.json are tuned against these.</summary>
    static readonly (string name, float t)[] Times = { ("dawn", .255f), ("morning", .32f), ("noon", .5f), ("afternoon", .6f), ("golden", .7f), ("dusk", .765f), ("night", .85f), ("midnight", 0f) };
    const int W = 1280, H = 720;
    string _dir = "";
    static Player P => Player.Instance!;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        _dir = ProjectSettings.GlobalizePath("res://") + "bot_out/scenery/";
        System.IO.Directory.CreateDirectory(_dir);
        foreach (var f in System.IO.Directory.GetFiles(_dir, "*.png")) System.IO.File.Delete(f);   // no stale pictures from an older run
        // (an unfocusable D3D12 window can stay grey: the water run keeps the plain always-on-top window instead)
        if (!OS.GetCmdlineUserArgs().Contains("--water")) DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.NoFocus, true);
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _ = Run();
    }
    // the follow camera and the UI re-capture the mouse on their own; a quiet run must never take it. The window never has focus, so
    // the game's own "in the background" frame cap must not slow the run either.
    public override void _Process(double delta)
    {
        if (Input.MouseMode != Input.MouseModeEnum.Visible) Input.MouseMode = Input.MouseModeEnum.Visible;
        if (Game.Background) Game.SetBackground(false);
        if (Player.Instance is { Dead: false } p) { p.Hp = Game.D.MaxHp(); p.Mp = Game.D.MaxMp(); }
    }

    static void Say(string s) => GD.Print("[SCENERY] " + s);
    async Task Secs(float s) => await ToSignal(GetTree().CreateTimer(s, true), "timeout");

    async Task Run()
    {
        try { if (OS.GetCmdlineUserArgs().Contains("--water")) await WaterTour(); else await Tour(); } catch (Exception e) { GD.PrintErr("[SCENERY] tour threw: " + e); }
        Say("done"); GetTree().Quit();
    }

    /// <summary>A viewpoint: where the hero stands (the block world streams around the hero), the free camera (null = the follow camera on the hero).</summary>
    record View(string Name, Vector3 Stand, Vector3? From, Vector3 At);

    List<View> Views()
    {
        var land = Lands.LandAt(0, 9) ?? Lands.All.FirstOrDefault();
        float D(float x, float z) => x * x + z * z;
        var v = new List<View>();
        // open grassland: the first flat, dry, open point on rings round the start, looking back toward the town
        var g = OpenSpot() ?? new Vector2(-46, 34);
        var gs = World.OnGround(g.X, g.Y, .5f); var toTown = new Vector3(-g.X, 0, -g.Y).Normalized();
        v.Add(new("grass", gs, gs + Vector3.Up * 2.4f, gs + toTown * 40f + Vector3.Up * 2f));
        // forest: inside the nearest forest-type region, a little above the canopy
        var fr = Lands.All.SelectMany(l => l.Regions).Where(r => r.b is "forest" or "pine" or "autumn" or "ancient").OrderBy(r => D(r.x, r.z)).Select(r => ((float x, float z, float r)?)(r.x, r.z, r.r)).FirstOrDefault();
        if (fr is { } f)
        {
            var c = World.OnGround(f.x, f.z, .5f); var from = World.OnGround(f.x + f.r * .3f, f.z + f.r * .1f, 0f) + Vector3.Up * 11f;
            v.Add(new("forest", World.OnGround(f.x + f.r * .3f, f.z + f.r * .1f, .5f), from, c + Vector3.Up * 4f));
        }
        // the home town from above its edge
        if (World.GetPoi("village") is { } vp)
        {
            var c = World.OnGround(vp.X, vp.Z, 0f); float r = Mathf.Max(vp.R, 20f);
            v.Add(new("town", World.OnGround(vp.X + r * .8f, vp.Z + r * .8f, .5f), World.OnGround(vp.X + r * .9f, vp.Z + r * .9f, 0f) + Vector3.Up * 12f, c + Vector3.Up * 2f));
        }
        // water: the nearest unfrozen lake, from above its east shore looking west across it (as DevCapture's lake views)
        if (Lands.All.SelectMany(l => l.Lakes).Where(l => !l.Name.Contains("Frost") && !float.IsNaN(l.Level)).OrderBy(l => D(l.X, l.Z)).FirstOrDefault() is { } lk)
            v.Add(new("water", World.OnGround(lk.X + lk.R * 1.35f + 10f, lk.Z, .5f), new Vector3(lk.X + lk.R * 1.6f, lk.Level + 12f, lk.Z + lk.R * .25f), new Vector3(lk.X - lk.R * .3f, lk.Level + 2f, lk.Z)));
        // a mountain of the home land, seen from its foot on the side toward the start
        if ((land?.Mts ?? Lands.All.SelectMany(l => l.Mts).ToList()).OrderBy(m => D(m.X, m.Z)).FirstOrDefault() is { } mt)
        {
            var dir = new Vector2(-mt.X, -mt.Z).Normalized(); var at = new Vector2(mt.X, mt.Z) + dir * mt.R * 1.15f;
            var st = World.OnGround(at.X, at.Y, .5f); float peak = World.GroundAt(mt.X, mt.Z);
            v.Add(new("mountain", st, st + Vector3.Up * 6f, new Vector3(mt.X, Mathf.Lerp(st.Y, peak, .55f), mt.Z)));
        }
        // the hero close up on the grass (follow camera; sun light on the face and gear)
        v.Add(new("hero", gs, null, default));
        return v;
    }

    /// <summary>The first flat, dry, open point 60..100 m round the start, away from places (DevCapture.FindSpot's rule).</summary>
    Vector2? OpenSpot()
    {
        var space = GetViewport().World3D.DirectSpaceState; var shape = new SphereShape3D { Radius = 3.5f };
        foreach (float r in new[] { 60f, 80f, 100f })
            for (int deg = 0; deg < 360; deg += 20)
            {
                float x = r * Mathf.Cos(Mathf.DegToRad(deg)), z = r * Mathf.Sin(Mathf.DegToRad(deg)), gy = World.GroundAt(x, z);
                if (gy <= Lands.WaterAt(x, z) + 1f) continue;
                if (new[] { (3f, 0f), (-3f, 0f), (0f, 3f), (0f, -3f) }.Any(o => Mathf.Abs(World.GroundAt(x + o.Item1, z + o.Item2) - gy) >= 1.2f)) continue;
                if (World.Pois.Any(p => new Vector2(p.X - x, p.Z - z).Length() <= 25f)) continue;
                var q = new PhysicsShapeQueryParameters3D { Shape = shape, Transform = new Transform3D(Basis.Identity, new Vector3(x, gy + 5f, z)) };
                if (Player.Instance != null) q.Exclude = new Godot.Collections.Array<Rid> { P.GetRid() };
                if (space.IntersectShape(q, 1).Count == 0) return new Vector2(x, z);
            }
        return null;
    }

    Camera3D? _free;
    void Cam(View v)
    {
        if (v.From == null)
        {
            _free?.QueueFree(); _free = null; P.Visible = true; P.Rig!.Camera.Current = true;
            P.Rig.Rotation = new Vector3(-.12f, P.Rotation.Y + Mathf.Pi * .8f, 0); P.Rig.Distance = 3.2f; return;
        }
        P.Visible = false;
        _free ??= new Camera3D { Fov = 60f, Far = 4500f }; if (_free.GetParent() == null) Game.Root!.AddChild(_free);
        _free.GlobalPosition = v.From.Value; _free.LookAt(v.At, Vector3.Up); _free.Current = true;
    }

    async Task Tour()
    {
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed); DisplayServer.WindowSetSize(new Vector2I(W, H));
        await Secs(3f);
        if (Player.Instance == null) { GD.PrintErr("[SCENERY] no player"); return; }
        World.FreezeTime = true; Weather.Force(0f); if (World.Realm != 0) World.ForceRealm(0);
        if (Game.Root?.GetNodeOrNull<CanvasLayer>("Hud") is { } hud) hud.Visible = false;
        var views = Views(); Say($"{views.Count} views: {string.Join(", ", views.Select(x => x.Name))}");
        var rep = new StringBuilder();
        rep.AppendLine("Scenery light report (tools/scenery.ps1, scripts/dev/SceneryShots.cs). Light: data/lighting.json keys over data/look.json env.");
        rep.AppendLine("Per picture: lum = mean luma (Rec.709 on sRGB, 0..255); p5 / p95 = 5th / 95th percentile luma (p95 - p5 = contrast spread);");
        rep.AppendLine("sat = mean HSV saturation (0..1); white% = pixels with luma > 235; sky = mean colour of the top 20% rows, ground = of the bottom 30% rows (hex sRGB).");
        rep.AppendLine($"Sheets: {string.Join(", ", views.Select(x => x.Name))} (left to right, top to bottom).");
        var rows = new List<string>();
        foreach (var v in views)
        {
            Hide(); P.Teleport(v.Stand, P.Rotation.Y); await Secs(.8f);
            for (int t = 0; t < 120 && BlockWorld.I != null && !BlockWorld.I.ReadyAround(P.GlobalPosition, 3); t++) await Secs(.1f);
            foreach (var n in GetTree().GetNodesInGroup("enemies")) if (n is Enemy e && e.GlobalPosition.DistanceTo(P.GlobalPosition) < 80f) e.QueueFree();
            Cam(v); await Secs(1.5f);
            foreach (var (tn, tod) in Times)
            {
                World.TimeOfDay = tod; Hide();
                await Secs(2.2f);   // the sun turns in steps, the sky's light probe updates over several frames, bounce light settles
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                var img = GetViewport().GetTexture().GetImage();
                if (img.GetWidth() != W || img.GetHeight() != H) img.Resize(W, H, Image.Interpolation.Bilinear);
                img.Convert(Image.Format.Rgb8); img.SavePng(_dir + $"{tn}_{v.Name}.png");
                rows.Add($"{tn,-10} {v.Name,-9} " + Measure(img));
                Say($"{tn}_{v.Name}");
            }
        }
        foreach (var (tn, _) in Times) Sheet(tn, views.Select(x => x.Name).ToList());
        rep.AppendLine($"{"time",-10} {"view",-9} {"lum",5} {"p5",4} {"p95",4} {"sat",5} {"white%",6}  sky     ground");
        foreach (var (tn, _) in Times) foreach (var r in rows.Where(r => r.StartsWith(tn + " "))) rep.AppendLine(r);
        rep.AppendLine();
        rep.AppendLine("Lighting keys at each time (sun colour x energy | fill colour x energy | exposure white contrast saturation):");
        foreach (var (tn, tod) in Times)
        {
            var k = Lighting.At(tod);
            rep.AppendLine($"{tn,-10} t {tod:0.000}  sun {k.Sun.ToHtml(false)} x{k.SunEnergy:0.00} | fill {k.Ambient.ToHtml(false)} x{k.AmbientEnergy:0.00} | exp {k.Exposure:0.00} white {k.White:0.0} con {k.Contrast:0.00} sat {k.Saturation:0.00}");
        }
        System.IO.File.WriteAllText(_dir + "report.txt", rep.ToString());
    }

    /// <summary>
    /// --scenery-shots --water: the block sea seen from a shore (the autoplay swim spot, 2026-12-06: the owner "water is odd still"; pale
    /// shards, bright straight lines and blocky squares on the surface). The same views with one thing off at a time, at noon:
    /// bot_out/scenery/water_&lt;view&gt;_&lt;variant&gt;.png. Variants: base, nofoam (shore foam), nospec (the specular reflection),
    /// noshadow (the sun's shadows), nogi (bounce light, whose reflections are blocky), none (all four off).
    /// </summary>
    async Task WaterTour()
    {
        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed); DisplayServer.WindowSetSize(new Vector2I(W, H));
        await Secs(3f);
        if (Player.Instance == null || World.I is not { } w) { GD.PrintErr("[SCENERY] no player"); return; }
        World.FreezeTime = true; Weather.Force(0f); if (World.Realm != 0) World.ForceRealm(0); World.TimeOfDay = .45f;
        var shore = new Vector2(-242, 774); var sea = new Vector2(-249, 798); var dir = (sea - shore).Normalized();
        var stand = World.OnGround(shore.X, shore.Y, .5f);
        Hide(); P.Teleport(stand, 0); await Secs(1f);
        for (int t = 0; t < 150 && BlockWorld.I != null && !BlockWorld.I.ReadyAround(P.GlobalPosition, 3); t++) await Secs(.1f);
        await Secs(2f);
        float wy = Lands.WaterAt(sea.X, sea.Y); if (float.IsNaN(wy) || wy < -50) wy = 0;
        var look = new Vector3(sea.X + dir.X * 25, wy, sea.Y + dir.Y * 25);
        var views = new (string n, Vector3 from, Vector3 at)[] {
            ("low", new Vector3(sea.X - dir.X * 6, wy + 2.2f, sea.Y - dir.Y * 6), look),
            ("high", new Vector3(sea.X - dir.X * 14, wy + 11f, sea.Y - dir.Y * 14), look),
            ("down", new Vector3(sea.X, wy + 5f, sea.Y), new Vector3(sea.X + dir.X * 3, wy, sea.Y + dir.Y * 3)) };
        var mat = Blocks.WaterMat as ShaderMaterial; var env = w.Env.Environment; bool gi0 = env.SdfgiEnabled, sh0 = w.Sun.ShadowEnabled;
        void Set(bool foam, bool spec, bool shadow, bool gi)
        {
            foreach (var m in new[] { mat, World.WaterMaterial }) { m?.SetShaderParameter("dbg_foam", foam ? 1f : 0f); m?.SetShaderParameter("dbg_spec", spec ? 1f : 0f); }
            w.Sun.ShadowEnabled = shadow && sh0; env.SdfgiEnabled = gi && gi0;
        }
        var variants = new (string n, bool foam, bool spec, bool shadow, bool gi)[] {
            ("base", true, true, true, true), ("nofoam", false, true, true, true), ("nospec", true, false, true, true),
            ("noshadow", true, true, false, true), ("nogi", true, true, true, false), ("none", false, false, false, false), ("nowater", true, true, true, true), ("flat", true, true, true, true) };
        Say($"water at y {wy:0.00}, stand {stand}, gi {gi0}, shadows {sh0}");
        foreach (var v in views)
        {
            P.Visible = false; _free ??= new Camera3D { Fov = 60f, Far = 4500f }; if (_free.GetParent() == null) Game.Root!.AddChild(_free);
            _free.GlobalPosition = v.from; _free.LookAt(v.at, Vector3.Up); _free.Current = true;
            foreach (var va in variants)
            {
                Set(va.foam, va.spec, va.shadow, va.gi); Hide();
                foreach (var m in new[] { mat, World.WaterMaterial }) { m?.SetShaderParameter("dbg_hide", va.n == "nowater" ? 1f : 0f); m?.SetShaderParameter("dbg_flat", va.n == "flat" ? 1f : 0f); } await Secs(va.gi ? 2.5f : 1.2f);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                var img = GetViewport().GetTexture().GetImage(); img.Convert(Image.Format.Rgb8);
                img.SavePng(_dir + $"water_{v.n}_{va.n}.png"); Say($"water_{v.n}_{va.n}");
            }
        }
        Set(true, true, true, true);
    }

    void Hide()
    {
        if (Game.Root?.GetNodeOrNull<CanvasLayer>("Hud") is { } hud && hud.Visible) hud.Visible = false;
        if (Ui.I != null && Ui.I.Visible) { Ui.I.Close(); Ui.I.Visible = false; }
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    /// <summary>Picture numbers (every 2nd pixel each way): mean luma, 5th / 95th percentile luma, mean saturation, share of near-white pixels, sky and ground mean colours.</summary>
    static string Measure(Image img)
    {
        var d = img.GetData(); int w = img.GetWidth(), h = img.GetHeight(); var hist = new int[256]; long n = 0; double sum = 0, sat = 0; long white = 0;
        double[] sky = new double[4], gnd = new double[4];
        for (int y = 0; y < h; y += 2)
            for (int x = 0; x < w; x += 2)
            {
                int i = (y * w + x) * 3; byte r = d[i], g = d[i + 1], b = d[i + 2];
                double l = .2126 * r + .7152 * g + .0722 * b; int li = Math.Clamp((int)l, 0, 255);
                hist[li]++; sum += l; n++; if (l > 235) white++;
                int mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)); sat += mx > 0 ? (mx - mn) / (double)mx : 0;
                var acc = y < h * .2f ? sky : y >= h * .7f ? gnd : null;
                if (acc != null) { acc[0] += r; acc[1] += g; acc[2] += b; acc[3]++; }
            }
        int Pct(double p) { long want = (long)(n * p), c = 0; for (int k = 0; k < 256; k++) { c += hist[k]; if (c > want) return k; } return 255; }
        static string Hex(double[] a) => a[3] > 0 ? $"{(int)(a[0] / a[3]):x2}{(int)(a[1] / a[3]):x2}{(int)(a[2] / a[3]):x2}" : "------";
        return $"{sum / n,5:0.0} {Pct(.05),4} {Pct(.95),4} {sat / n,5:0.00} {100.0 * white / n,6:0.0}  {Hex(sky)}  {Hex(gnd)}";
    }

    /// <summary>One contact sheet per time: the views at half size, 3 across.</summary>
    void Sheet(string tn, List<string> names)
    {
        int cw = W / 2, ch = H / 2, cols = 3, rowsN = (names.Count + cols - 1) / cols;
        var sheet = Image.CreateEmpty(cw * cols, ch * rowsN, false, Image.Format.Rgb8); sheet.Fill(new Color(.1f, .1f, .1f));
        for (int i = 0; i < names.Count; i++)
        {
            var path = _dir + $"{tn}_{names[i]}.png"; if (!System.IO.File.Exists(path)) continue;
            var im = Image.LoadFromFile(path); im.Convert(Image.Format.Rgb8); im.Resize(cw, ch, Image.Interpolation.Bilinear);
            sheet.BlitRect(im, new Rect2I(0, 0, cw, ch), new Vector2I(i % cols * cw, i / cols * ch));
        }
        sheet.SavePng(_dir + $"sheet_{tn}.png");
    }
}
