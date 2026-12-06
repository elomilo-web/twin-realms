using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>The forge designer's editing state (kept while the window rebuilds or closes).</summary>
public static class ForgeEdit
{
    public static ForgeDesign? Design;
    /// <summary>0 = erase, 1..4 = paint that part, 5 = place stamps.</summary>
    public static int Tool = 1;
    public static string Stamp = "gem", StampMat = "crystal", Name = "";
    public static int StampSize = 1, StampRot;
    public static bool Mirror = true, Dirty;
    /// <summary>2026-12-06: the owned weapon being reforged (SmithBench.cs Reforge tab), or null for a new weapon.</summary>
    public static Item? Reforge;
    public static readonly Color[] PartCol = { new(0, 0, 0, 0), new("e8f0ff"), new("ffd24a"), new("b07a48"), new("c88cff") };
}

/// <summary>The forge designer's grid: 16 x 32 cells drawn blade up; left-drag paints the chosen part (or places a stamp), right-drag erases.</summary>
public partial class ForgeCanvas : Control
{
    public const float Px = 15f, Left = 34f;
    public event Action? Changed;
    Vector2I _hover = new(-1, -1); int _drag;   // 1 painting, 2 erasing

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(Left + ForgeDesign.W * Px + 6, ForgeDesign.H * Px + 4);
        MouseFilter = MouseFilterEnum.Stop; FocusMode = FocusModeEnum.None;
        MouseExited += () => { _hover = new(-1, -1); _drag = 0; QueueRedraw(); };
    }
    static Vector2I CellAt(Vector2 p) => new(Mathf.FloorToInt((p.X - Left) / Px), ForgeDesign.H - 1 - Mathf.FloorToInt(p.Y / Px));

    public override void _GuiInput(InputEvent e)
    {
        var d = ForgeEdit.Design; if (d == null) return;
        if (e is InputEventMouseButton mb)
        {
            if (!mb.Pressed) { _drag = 0; AcceptEvent(); return; }
            if (mb.ButtonIndex != MouseButton.Left && mb.ButtonIndex != MouseButton.Right) return;
            var c = CellAt(mb.Position); if (!ForgeDesign.In(c.X, c.Y)) return;
            bool erase = mb.ButtonIndex == MouseButton.Right || ForgeEdit.Tool == 0;
            if (!erase && ForgeEdit.Tool == 5) { PlaceStamp(d, c); _drag = 0; }
            else { _drag = erase ? 2 : 1; Apply(d, c, erase); }
            AcceptEvent();
        }
        else if (e is InputEventMouseMotion mm)
        {
            var c = CellAt(mm.Position); if (c != _hover) { _hover = c; QueueRedraw(); }
            if (_drag > 0 && ForgeDesign.In(c.X, c.Y))
            {
                bool held = _drag == 2 ? (mm.ButtonMask & (MouseButtonMask.Right | MouseButtonMask.Left)) != 0 : (mm.ButtonMask & MouseButtonMask.Left) != 0;
                if (held) Apply(d, c, _drag == 2); else _drag = 0;
            }
            AcceptEvent();
        }
    }

    void Apply(ForgeDesign d, Vector2I c, bool erase)
    {
        byte v = erase ? ForgeDesign.Empty : (byte)Mathf.Clamp(ForgeEdit.Tool, 1, 4);
        bool changed = false;
        void Set(int x, int y)
        {
            if (d[x, y] != v) { d[x, y] = v; changed = true; }
            if (erase && d.Stamps.RemoveAll(s => s.Y == y && (s.X2 == 2 * x + 1 || (s.X2 == 16 && (x == 7 || x == 8)))) > 0) changed = true;
        }
        Set(c.X, c.Y); if (ForgeEdit.Mirror) Set(ForgeDesign.W - 1 - c.X, c.Y);
        if (changed) { ForgeEdit.Dirty = true; QueueRedraw(); Changed?.Invoke(); }
    }

    void PlaceStamp(ForgeDesign d, Vector2I c)
    {
        bool centre = ForgeEdit.Mirror && (c.X == 7 || c.X == 8);
        int x2 = centre ? 16 : 2 * c.X + 1;
        void Put(int xx, bool flip)
        {
            d.Stamps.RemoveAll(s => s.X2 == xx && s.Y == c.Y);
            if (d.Stamps.Count >= ForgeDesign.MaxStamps) { Ui.Note($"At most {ForgeDesign.MaxStamps} stamps on one weapon", new Color(1, .6f, .5f)); return; }
            d.Stamps.Add(new ForgeStamp { Kind = ForgeEdit.Stamp, Mat = ForgeEdit.StampMat, X2 = xx, Y = c.Y, Size = ForgeEdit.StampSize, Rot = ForgeEdit.StampRot, Flip = flip });
        }
        Put(x2, false); if (ForgeEdit.Mirror && !centre) Put(2 * ForgeDesign.W - x2, true);
        Sfx.Play("click"); ForgeEdit.Dirty = true; QueueRedraw(); Changed?.Invoke();
    }

    public override void _Draw()
    {
        var d = ForgeEdit.Design; if (d == null) return;
        const int W = ForgeDesign.W, H = ForgeDesign.H; var font = ThemeDB.FallbackFont;
        DrawRect(new Rect2(Left - 2, -2, W * Px + 4, H * Px + 4), new Color(.03f, .04f, .06f, .95f));
        Rect2 R(int x, int y) => new(Left + x * Px, (H - 1 - y) * Px, Px, Px);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                byte p = d[x, y]; var r = R(x, y);
                if (p == ForgeDesign.Empty) { DrawRect(r, (x + y) % 2 == 0 ? new Color(.1f, .11f, .14f) : new Color(.13f, .14f, .17f)); continue; }
                var col = ForgeDesign.Mat(d.MatOf(p)).Col;
                DrawRect(r, col.Darkened(.15f));
                DrawRect(r.Grow(-1.5f), ForgeEdit.PartCol[p] with { A = .9f }, false, 1.5f);
            }
        // the hand row and the centre line
        var hr = new Rect2(Left, (H - 1 - ForgeDesign.HandRow) * Px, W * Px, Px);
        DrawRect(hr, new Color(1f, .8f, .3f, .14f)); DrawRect(hr, new Color(1f, .8f, .3f, .9f), false, 1.5f);
        DrawString(font, new Vector2(0, hr.Position.Y + Px - 3), "hand", HorizontalAlignment.Left, Left - 2, 10, new Color(1f, .82f, .35f));
        DrawLine(new Vector2(Left + W / 2 * Px, 0), new Vector2(Left + W / 2 * Px, H * Px), new Color(1, 1, 1, .18f), 1f);
        for (int y = 0; y <= H; y += 4) DrawLine(new Vector2(Left - 4, y * Px), new Vector2(Left, y * Px), new Color(1, 1, 1, .3f), 1f);
        // stamps
        foreach (var s in d.Stamps)
        {
            var c = new Vector2(Left + s.X * Px, (H - s.Y - .5f) * Px); var col = ForgeDesign.Mat(s.Mat).Col; float r = Px * (.35f + .2f * s.Size);
            var dir = (s.Rot & 3) switch { 0 => Vector2.Up, 1 => Vector2.Right, 2 => Vector2.Down, _ => Vector2.Left }; if (s.Flip) dir.X = -dir.X;
            var side = new Vector2(-dir.Y, dir.X); var ol = new Color(0, 0, 0, .85f);
            switch (s.Kind)
            {
                case "gem": { var pts = new[] { c + Vector2.Up * r, c + Vector2.Right * r * .8f, c + Vector2.Down * r, c + Vector2.Left * r * .8f }; DrawColoredPolygon(pts, col); DrawPolyline(pts.Append(pts[0]).ToArray(), ol, 1f); break; }
                case "orb": DrawCircle(c, r, col); DrawArc(c, r, 0, Mathf.Tau, 16, ol, 1f); break;
                case "spike": { var pts = new[] { c + side * r * .5f, c + dir * r * 2f, c - side * r * .5f }; DrawColoredPolygon(pts, col); DrawPolyline(pts.Append(pts[0]).ToArray(), ol, 1f); break; }
                case "ring": DrawArc(c, r, 0, Mathf.Tau, 18, col, 3f); break;
                case "crescent": { float a0 = dir.Angle(); DrawArc(c + dir * r * .2f, r * 1.4f, a0 - 1.2f, a0 + 1.2f, 12, col, 3.5f); break; }
                case "wing":
                    {   // drawn unmirrored, then mirrored across the stamp as the mesh is
                        var d0 = (s.Rot & 3) switch { 0 => Vector2.Up, 1 => Vector2.Right, 2 => Vector2.Down, _ => Vector2.Left }; var s0 = new Vector2(-d0.Y, d0.X);
                        var pts = new[] { c, c + s0 * r * .4f, c + (s0 * 1.6f + d0 * 1.2f) * r, c + (s0 * .4f + d0 * 1.6f) * r };
                        if (s.Flip) for (int i = 0; i < pts.Length; i++) pts[i] = new Vector2(2 * c.X - pts[i].X, pts[i].Y);
                        DrawColoredPolygon(pts, col); DrawPolyline(pts.Append(pts[0]).ToArray(), ol, 1f); break;
                    }
                case "fuller": { float len = (1 + 2 * s.Size) * Px * .5f; var a = (s.Rot & 1) == 0 ? Vector2.Up : Vector2.Right; DrawLine(c - a * len, c + a * len, col, 4f); DrawLine(c - a * len, c + a * len, ol with { A = .5f }, 1f); break; }
                case "rivets": { var a = (s.Rot & 1) == 0 ? Vector2.Right : Vector2.Up; foreach (float k in new[] { -1f, 1f }) { DrawCircle(c + a * k * Px * .35f, 2.6f, col); DrawArc(c + a * k * Px * .35f, 2.6f, 0, Mathf.Tau, 8, ol, 1f); } break; }
            }
        }
        if (ForgeDesign.In(_hover.X, _hover.Y))
        {
            DrawRect(R(_hover.X, _hover.Y), Colors.White, false, 1.5f);
            if (ForgeEdit.Mirror) DrawRect(R(W - 1 - _hover.X, _hover.Y), new Color(1, 1, 1, .45f), false, 1f);
        }
    }
}

/// <summary>The forge designer's live 3D view of the weapon: its real mesh turning slowly in a little world of its own.</summary>
public partial class ForgePreview : SubViewportContainer
{
    SubViewport _vp = null!; Node3D _pivot = null!, _hold = null!; Camera3D _cam = null!; MeshInstance3D? _mi; Label3D? _scale;
    public bool Spin = true;
    public override void _Ready()
    {
        Stretch = true; MouseFilter = MouseFilterEnum.Stop; ProcessMode = ProcessModeEnum.Always;
        _vp = new SubViewport { OwnWorld3D = true, Size = new Vector2I(300, 360), RenderTargetUpdateMode = SubViewport.UpdateMode.Always, Msaa3D = Viewport.Msaa.Msaa4X }; AddChild(_vp);
        var env = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.07f, .08f, .11f), AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(.75f, .78f, .85f), AmbientLightEnergy = .55f };
        _vp.AddChild(new WorldEnvironment { Environment = env });
        _vp.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, 30, 0), LightEnergy = 1.25f });
        _vp.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-10, 200, 0), LightEnergy = .45f, LightColor = new Color(.7f, .8f, 1f) });
        _cam = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 2, Position = new Vector3(0, 0, 4), Current = true }; _vp.AddChild(_cam);
        _pivot = new Node3D(); _vp.AddChild(_pivot);
        _hold = new Node3D { Rotation = new Vector3(Mathf.Pi / 2, 0, 0) }; _pivot.AddChild(_hold);   // the weapon's -Z (blade) up, its flat side to the camera
        _scale = new Label3D { FontSize = 28, PixelSize = .003f, Modulate = new Color(1, 1, 1, .6f), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = true }; _vp.AddChild(_scale);
        if (ForgeEdit.Design != null) ShowDesign(ForgeEdit.Design);
    }
    public void ShowDesign(ForgeDesign d)
    {
        if (_hold == null) return;
        var b = ForgeMesh.Get(d, null);
        if (_mi == null) { _mi = new MeshInstance3D(); _hold.AddChild(_mi); }
        _mi.Mesh = b.Mesh;
        float len = Mathf.Max(.2f, b.Tip + b.Tail), mid = (b.Tip - b.Tail) / 2;
        _hold.Position = new Vector3(0, -mid, 0);
        _cam.Size = len * 1.12f + .08f;
        if (_scale != null) { _scale.Text = $"{len:0.00} m"; _scale.Position = new Vector3(0, -_cam.Size * .46f, 1); _scale.FontSize = 28; _scale.PixelSize = _cam.Size * .0016f; }
    }
    public override void _Process(double delta) { if (Spin && _pivot != null) _pivot.RotateY((float)delta * .7f); }
    public override void _GuiInput(InputEvent e)
    {   // click toggles the turning; dragging turns it by hand
        if (e is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left) { Spin = !Spin; AcceptEvent(); }
        else if (e is InputEventMouseMotion mm && (mm.ButtonMask & MouseButtonMask.Left) != 0) { Spin = false; _pivot.RotateY(mm.Relative.X * .01f); AcceptEvent(); }
    }
}

/// <summary>
/// The forge's "Create weapon": pick a type, paint the weapon's parts on the grid (mirror, templates), give each part a material, add
/// stamps (gems, spikes, rings...), watch the live 3D preview, then forge it for its materials and gold. The item keeps the design
/// (Item.Forge) and is drawn from it wherever it is held (Weapons.Build -> ForgeMesh); stats come from the type and the materials.
/// </summary>
public partial class Ui
{
    public void OpenForgeDesigner()
    {
        var d = Game.D; var types = ForgeDesign.Types(); if (types.Count == 0) return;
        var fd = ForgeEdit.Design ??= ForgeDesign.For(types.Contains("sword") ? "sword" : types[0]);
        if (!types.Contains(fd.Wt)) fd.Wt = types[0];
        var v = Frame("forgedesign", "Smithing Bench", BenchSize, OpenForgeDesigner); HideTip(); SmithTabs(v, "weapon");
        if (ForgeEdit.Reforge != null && !OwnsPiece(ForgeEdit.Reforge)) ForgeEdit.Reforge = null;
        var rf = ForgeEdit.Reforge;
        if (rf != null)
        {
            var rb = new HBoxContainer(); rb.AddThemeConstantOverride("separation", 10); v.AddChild(rb);
            Lbl($"Reforging {rf.Name}: reshape it and change its materials. Its runes, gems, bonus stats, hone and level stay.", 14, rf.Color.Lightened(.2f), rb).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            rb.AddChild(Btn("Stop reforging (new weapon)", () => { ForgeEdit.Reforge = null; OpenForgeDesigner(); }, true));
        }

        // ---- top: gold, type, templates, other benches
        var top = new HBoxContainer(); top.AddThemeConstantOverride("separation", 10); v.AddChild(top);
        Lbl($"{d.Gold} G", 18, Gold, top);
        Lbl("Type", 14, Dim, top);
        var tp = new OptionButton { FocusMode = Control.FocusModeEnum.None };
        for (int i = 0; i < types.Count; i++) { tp.AddItem(Weapons.Get(types[i]).Name + (Weapons.Get(types[i]).Hands > 1 ? "  (two hands)" : "")); tp.SetItemMetadata(i, types[i]); if (types[i] == fd.Wt) tp.Select(i); }
        tp.ItemSelected += i =>
        {
            string wt = tp.GetItemMetadata((int)i).AsString();
            if (!ForgeEdit.Dirty) { var nd = ForgeDesign.For(wt); ForgeEdit.Design = nd; } else fd.Wt = wt;
            OpenForgeDesigner();
        };
        top.AddChild(tp);
        Lbl("Start from", 14, Dim, top);
        foreach (var tn in ForgeDesign.Templates) { string t = tn; top.AddChild(Btn(t, () => { fd.ApplyTemplate(t); ForgeEdit.Dirty = false; OpenForgeDesigner(); }, true)); }
        top.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 16); v.AddChild(cols);

        // ---- left: tools and stamps
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(250, 0) }; left.AddThemeConstantOverride("separation", 5); cols.AddChild(left);
        Header("Paint", left);
        var tg = new GridContainer { Columns = 2 }; tg.AddThemeConstantOverride("h_separation", 4); tg.AddThemeConstantOverride("v_separation", 4); left.AddChild(tg);
        void ToolBtn(int t, string label, Color col)
        {
            var b = Btn(label, () => { ForgeEdit.Tool = t; OpenForgeDesigner(); }, true); b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; b.AddThemeColorOverride("font_color", col); Mark(b, ForgeEdit.Tool == t); tg.AddChild(b);
        }
        for (int p = 1; p <= 4; p++) ToolBtn(p, ForgeDesign.PartNames[p], ForgeEdit.PartCol[p]);
        ToolBtn(0, "Erase", Dim); ToolBtn(5, "Place stamp", UiTheme.Highlight);
        var mr = new HBoxContainer(); mr.AddThemeConstantOverride("separation", 4); left.AddChild(mr);
        var mb = Btn((ForgeEdit.Mirror ? "[x]" : "[  ]") + " Mirror", () => { ForgeEdit.Mirror = !ForgeEdit.Mirror; OpenForgeDesigner(); }, true); Mark(mb, ForgeEdit.Mirror); mb.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; mr.AddChild(mb);
        var cb = Btn("Clear all", () => { fd.Clear(); ForgeEdit.Dirty = true; OpenForgeDesigner(); }, true); cb.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; mr.AddChild(cb);

        Header("Stamps", left);
        var sg = new GridContainer { Columns = 2 }; sg.AddThemeConstantOverride("h_separation", 4); sg.AddThemeConstantOverride("v_separation", 4); left.AddChild(sg);
        foreach (var (id, sname, about) in ForgeDesign.StampKinds)
        {
            string k = id; var b = Btn(sname, () => { ForgeEdit.Stamp = k; ForgeEdit.Tool = 5; OpenForgeDesigner(); }, true);
            b.TooltipText = about; b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; Mark(b, ForgeEdit.Stamp == k && ForgeEdit.Tool == 5); sg.AddChild(b);
        }
        var zr = new HBoxContainer(); zr.AddThemeConstantOverride("separation", 4); left.AddChild(zr); Lbl("Size", 13, Dim, zr);
        for (int z = 1; z <= 3; z++) { int s = z; var b = Btn(z.ToString(), () => { ForgeEdit.StampSize = s; OpenForgeDesigner(); }, true); Mark(b, ForgeEdit.StampSize == s); b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; zr.AddChild(b); }
        var rr = new HBoxContainer(); rr.AddThemeConstantOverride("separation", 4); left.AddChild(rr); Lbl("Turn", 13, Dim, rr);
        string[] rn = { "Up", "Right", "Down", "Left" };
        for (int r = 0; r < 4; r++) { int s = r; var b = Btn(rn[r], () => { ForgeEdit.StampRot = s; OpenForgeDesigner(); }, true); Mark(b, ForgeEdit.StampRot == s); b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; rr.AddChild(b); }
        Lbl("Stamp material", 13, Dim, left);
        left.AddChild(MatPicker(ForgeEdit.StampMat, k => { ForgeEdit.StampMat = k; OpenForgeDesigner(); }));
        var rs = Btn($"Remove all stamps ({fd.Stamps.Count})", () => { fd.Stamps.Clear(); ForgeEdit.Dirty = true; OpenForgeDesigner(); }, true); left.AddChild(rs);
        CraftHint(left, "Left-click or drag paints (or places the stamp), right-click erases. Mirror copies to the other side; a stamp on the two middle columns sits on the centre line.", 12);

        // ---- middle: the grid
        var mid = new VBoxContainer(); mid.AddThemeConstantOverride("separation", 4); cols.AddChild(mid);
        var (cs, cw) = ForgeDesign.CellSize(fd.Wt);
        Header($"Design grid   {ForgeDesign.W} x {ForgeDesign.H}", mid);
        Lbl($"A cell is {cw * 100:0.#} cm across, {cs * 100:0.#} cm along", 12, Dim, mid);
        var canvas = new ForgeCanvas(); mid.AddChild(canvas);

        // ---- right: preview, materials, stats, cost, forge
        var right = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; right.AddThemeConstantOverride("separation", 6); cols.AddChild(right);
        var pr = new HBoxContainer(); pr.AddThemeConstantOverride("separation", 12); right.AddChild(pr);
        var preview = new ForgePreview { CustomMinimumSize = new Vector2(260, 330) }; preview.TooltipText = "Click: stop / start turning. Drag: turn it."; pr.AddChild(preview);
        var mats = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; mats.AddThemeConstantOverride("separation", 4); pr.AddChild(mats);
        Header("Materials", mats); Action? refresh = null;
        for (int p = 1; p <= 4; p++)
        {
            int part = p; var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 6); mats.AddChild(row);
            var nl = Lbl(ForgeDesign.PartNames[p], 13, ForgeEdit.PartCol[p], row); nl.CustomMinimumSize = new Vector2(96, 0);
            var pk = MatPicker(fd.PartMat[p - 1], k => { fd.PartMat[part - 1] = k; refresh?.Invoke(); canvas.QueueRedraw(); }); pk.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; row.AddChild(pk);
        }
        var stats = new VBoxContainer(); stats.AddThemeConstantOverride("separation", 1); mats.AddChild(stats);

        Header("Cost", right);
        var costRow = new HBoxContainer(); costRow.AddThemeConstantOverride("separation", 10); right.AddChild(costRow);
        var nr = new HBoxContainer(); nr.AddThemeConstantOverride("separation", 6); right.AddChild(nr);
        Lbl("Name", 13, Dim, nr);
        var name = new LineEdit { Text = ForgeEdit.Name, MaxLength = 32, PlaceholderText = "(leave empty for a plain name)", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; nr.AddChild(name);
        name.TextChanged += t => ForgeEdit.Name = t;
        var problem = Row(right, "", new Color(1f, .6f, .5f), 13);
        var fr = new HBoxContainer(); fr.AddThemeConstantOverride("separation", 8); right.AddChild(fr);
        DesignLibrary(right, "F1;", ForgeEdit.Name, fd.Encode, code => { if (ForgeDesign.Decode(code) is { } ld) { ForgeEdit.Design = ld; ForgeEdit.Dirty = true; OpenForgeDesigner(); } });
        var forge = Btn(rf != null ? "Reforge it" : "Forge it", () => ForgeIt(fd)); forge.CustomMinimumSize = new Vector2(150, 38); fr.AddChild(forge);
        CraftHint(fr, "The blade / head's material sets the rarity and most of the damage; the other parts add a little. Spikes and crescents add damage, gems and orbs add mana.", 12).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;

        void Refresh()
        {
            preview.ShowDesign(fd);
            foreach (var c in stats.GetChildren()) c.QueueFree();
            foreach (var c in costRow.GetChildren()) c.QueueFree();
            var it = fd.MakeItem(d.Level, ForgeEdit.Name);
            Lbl($"{Items.RarityName(it.Rar)} {Weapons.Get(fd.Wt).Name}   Lv {it.Lvl}", 14, it.Color.Lightened(.15f), stats);
            Lbl($"Damage {it.Dmg}   ({fd.DamageMul() * 100:0}% of a usual one)" + (it.Mp > 0 ? $"   Mana +{it.Mp}" : "") + (it.Sp > 0 ? $"   Spell +{it.Sp * 100:0}%" : ""), 13, Colors.White, stats);
            string sn = Weapons.SizeName(it.Size);
            Lbl($"Size {(sn != "" ? sn : "plain")} ({it.Size:0.00}): reach {(Weapons.SizeReach(it) - 1) * 100:+0;-0}%" + (GearFx.Get(it.Elem) is { } el ? $"   {el.Word}: {el.Status}" : ""), 13, Dim, stats);
            var ms = fd.Measure(); var (fam, guess) = fd.GuessType(types);
            Lbl($"Length {ms.length * 100:0} cm (reach {ms.reach * 100:0} cm from the hand), width {ms.width * 100:0.#} cm, weight {ms.weight:0.0} kg, balance {ms.balance * 100:0} cm up", 12, Colors.White, stats);
            Lbl($"Swing: reach x{Weapons.SizeReach(it):0.00}, arc x{Weapons.SizeArc(it):0.00}, speed x{Weapons.SizeSpeed(it):0.00};  weight {(fd.WeightMul() - 1) * 100:+0;-0}% damage", 12, Dim, stats);
            if (fam != "") Lbl($"The shape reads as a {fam.ToLowerInvariant()}" + (guess != fd.Wt ? $" ({Weapons.Get(guess).Name}): pick that type above to fight like one" : ""), 12, guess != fd.Wt ? new Color(1f, .8f, .45f) : Good, stats);
            Lbl($"{fd.Painted} cells, {fd.Stamps.Count} stamps", 12, Dim, stats);
            var (gold, cost) = rf != null ? ReforgeCost(fd.Cost(d.Level)) : fd.Cost(d.Level);
            Lbl($"{gold} G", 15, d.Gold >= gold ? UiTheme.Highlight : Bad, costRow);
            foreach (var (id, need) in cost)
            {
                int got = d.Mats.GetValueOrDefault(id); var cell = new VBoxContainer { TooltipText = GatherDb.Mat(id).Name }; cell.AddThemeConstantOverride("separation", 0); costRow.AddChild(cell);
                var w = new CenterContainer(); w.AddChild(IngSlot(id, 36)); cell.AddChild(w); var cl = Lbl($"{got}/{need}", 12, got >= need ? Good : Bad, cell); cl.HorizontalAlignment = HorizontalAlignment.Center;
            }
            string? why = fd.Problem(); if (why == null && d.Gold < gold) why = "Not enough gold."; if (why == null && !CanPay(cost)) why = "Not enough materials (smelt bars at the forge or the smith's bench).";
            problem.Text = why ?? ""; forge.Disabled = why != null; forge.AddThemeColorOverride("font_color", why == null ? UiTheme.Highlight : Dim);
        }
        refresh = Refresh; canvas.Changed += Refresh;
        Callable.From(Refresh).CallDeferred();   // once the preview's little world exists
    }

    /// <summary>A material choice for the forge designer: every forge material, with how many of it the pack holds.</summary>
    OptionButton MatPicker(string cur, Action<string> pick)
    {
        var d = Game.D; var ob = new OptionButton { FocusMode = Control.FocusModeEnum.None, ClipText = true };
        for (int i = 0; i < ForgeDesign.Mats.Count; i++)
        {
            var m = ForgeDesign.Mats[i]; ob.AddItem($"{m.Name}  ({d.Mats.GetValueOrDefault(m.MatId)} {GatherDb.Mat(m.MatId).Name})"); ob.SetItemMetadata(i, m.Key);
            var img = Image.CreateEmpty(12, 12, false, Image.Format.Rgba8); img.Fill(m.Col); ob.SetItemIcon(i, ImageTexture.CreateFromImage(img));
            if (m.Key == cur) ob.Select(i);
        }
        ob.ItemSelected += i => { Sfx.Play("click"); pick(ob.GetItemMetadata((int)i).AsString()); };
        return ob;
    }

    void ForgeIt(ForgeDesign fd)
    {
        var d = Game.D;
        if (fd.Problem() is { } why) { Note(why, new Color(1, .5f, .5f)); Sfx.UiError(); return; }
        var rf = ForgeEdit.Reforge != null && OwnsPiece(ForgeEdit.Reforge) ? ForgeEdit.Reforge : null;
        var (gold, cost) = rf != null ? ReforgeCost(fd.Cost(d.Level)) : fd.Cost(d.Level);
        if (d.Gold < gold) { Note("Not enough gold", new Color(1, .5f, .5f)); Sfx.UiError(); return; }
        if (!CanPay(cost)) { Note("Not enough materials: " + BarCostText(cost), new Color(1, .5f, .5f)); Sfx.UiError(); return; }
        if (rf == null && d.Inv.Count >= 28) { Note("Pack is full", new Color(1, .5f, .5f)); Sfx.UiError(); return; }
        var design = fd.Copy(); string name = ForgeEdit.Name;
        // 2026-12-06: the anvil's minigame (SmithMinigame.cs): the score sets the success chance and the quality
        SmithGame.Run(rf != null ? "reforge " + rf.Name : "forge a " + Weapons.Get(design.Wt).Name.ToLowerInvariant(), (score, ok, q) =>
        {
            if (d.Gold < gold || !CanPay(cost)) { Note("Not enough gold or materials any more", new Color(1, .5f, .5f)); OpenForgeDesigner(); return; }
            if (!ok) { LoseHalf(cost); Sfx.Play("hit", .6f, .6f); Note("The steel cracked in the quench: half the materials are lost (the gold is kept)", new Color(1f, .55f, .45f)); Game.Notify(); Game.Save(); OpenForgeDesigner(); return; }
            d.Gold -= gold; Pay(cost);
            Item it;
            if (rf != null) { ReforgeWeapon(rf, design, name, q); it = rf; ForgeEdit.Reforge = null; }
            else { it = design.MakeItem(d.Level, name); SmithGame.Apply(it, q); d.Inv.Add(it); }
            LifeSkills.Award("smithing", (rf != null ? 8 : 15) + design.Painted / 8 + design.Stamps.Count * 2 + q * 4);
            Sfx.Play("hit"); Sfx.Play("level"); Sfx.UiConfirm();
            Note(rf != null ? $"Reforged {it.Name}" : $"Forged {it.Name}: it is in your pack", it.Color.Lightened(.2f));
            Game.Notify(); Game.Save(); OpenForgeDesigner();
        });
    }
}
