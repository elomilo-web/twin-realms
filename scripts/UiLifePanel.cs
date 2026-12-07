using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>A life skill's picture: a vector icon from Icons.cs when it has one, else a small glyph drawn here (fish, boat, note, coin,
/// compass, boot, wave, relic...) or the skill's first letter on a disc. Drawn once per redraw (no per-frame work).</summary>
public partial class LifeIcon : Control
{
    public string Icon = "", Letter = ""; public Color Col = new(.85f, .72f, .4f);
    static readonly HashSet<string> Vector = new() { "ore", "log", "herb", "berry", "mushroom", "hide", "meat", "crystal", "fire", "heal", "hp", "mp", "sword", "shield", "armor", "hands", "feet", "head", "cape", "trinket", "axe", "bow", "staff", "wand", "cube", "zap", "nova", "poison", "shadow", "dagger", "mace", "spear", "pet_collar" };
    public LifeIcon() { MouseFilter = MouseFilterEnum.Ignore; }
    public override void _Draw()
    {
        var sz = Size; float s = Mathf.Min(sz.X, sz.Y); var c = sz / 2f;
        DrawCircle(c, s * .5f, new Color(0, 0, 0, .45f)); DrawArc(c, s * .5f - 1, 0, Mathf.Tau, 28, Col with { A = .8f }, 1.5f, true);
        if (Vector.Contains(Icon)) { Icons.Draw(this, Icon, c, s * .78f); return; }
        float r = s * .32f; var k = Col.Lightened(.25f); var dk = Col.Darkened(.45f); float w = Mathf.Max(1.5f, s * .07f);
        switch (Icon)
        {
            case "fish":
                DrawColoredPolygon(new[] { c + new Vector2(-r, 0), c + new Vector2(-r * .2f, -r * .55f), c + new Vector2(r * .5f, -r * .2f), c + new Vector2(r * .5f, r * .2f), c + new Vector2(-r * .2f, r * .55f) }, new Color(.55f, .8f, 1f));
                DrawColoredPolygon(new[] { c + new Vector2(r * .45f, 0), c + new Vector2(r * 1.05f, -r * .5f), c + new Vector2(r * 1.05f, r * .5f) }, new Color(.4f, .65f, .95f));
                DrawCircle(c + new Vector2(-r * .55f, -r * .1f), s * .04f, Colors.Black); break;
            case "boat":
                DrawColoredPolygon(new[] { c + new Vector2(-r * 1.05f, r * .15f), c + new Vector2(r * 1.05f, r * .15f), c + new Vector2(r * .7f, r * .65f), c + new Vector2(-r * .7f, r * .65f) }, new Color(.62f, .42f, .25f));
                DrawLine(c + new Vector2(0, r * .15f), c + new Vector2(0, -r * .95f), dk, w);
                DrawColoredPolygon(new[] { c + new Vector2(r * .08f, -r * .9f), c + new Vector2(r * .8f, 0), c + new Vector2(r * .08f, 0) }, new Color(.95f, .93f, .85f)); break;
            case "note":
                DrawLine(c + new Vector2(-r * .4f, r * .55f), c + new Vector2(-r * .4f, -r * .8f), k, w); DrawLine(c + new Vector2(r * .6f, r * .35f), c + new Vector2(r * .6f, -r), k, w);
                DrawLine(c + new Vector2(-r * .4f, -r * .8f), c + new Vector2(r * .6f, -r), k, w * 1.6f);
                DrawCircle(c + new Vector2(-r * .62f, r * .58f), r * .28f, k); DrawCircle(c + new Vector2(r * .38f, r * .38f), r * .28f, k); break;
            case "coin":
                DrawCircle(c, r * .95f, new Color(.95f, .78f, .25f)); DrawArc(c, r * .7f, 0, Mathf.Tau, 24, new Color(.7f, .5f, .1f), w, true);
                DrawLine(c + new Vector2(0, -r * .45f), c + new Vector2(0, r * .45f), new Color(.7f, .5f, .1f), w); break;
            case "compass":
                DrawArc(c, r, 0, Mathf.Tau, 28, k, w, true);
                DrawColoredPolygon(new[] { c + new Vector2(0, -r * .9f), c + new Vector2(r * .22f, 0), c + new Vector2(-r * .22f, 0) }, new Color(.9f, .3f, .25f));
                DrawColoredPolygon(new[] { c + new Vector2(0, r * .9f), c + new Vector2(r * .22f, 0), c + new Vector2(-r * .22f, 0) }, new Color(.9f, .9f, .9f)); break;
            case "boot":
                DrawColoredPolygon(new[] { c + new Vector2(-r * .45f, -r * .9f), c + new Vector2(r * .15f, -r * .9f), c + new Vector2(r * .15f, r * .2f), c + new Vector2(r * .95f, r * .45f), c + new Vector2(r * .95f, r * .8f), c + new Vector2(-r * .45f, r * .8f) }, new Color(.6f, .42f, .28f)); break;
            case "wave":
                for (int i = 0; i < 2; i++) { float y = (i - .5f) * r * .8f; DrawArc(c + new Vector2(-r * .5f, y), r * .5f, Mathf.Pi, Mathf.Tau, 10, new Color(.45f, .75f, 1f), w, true); DrawArc(c + new Vector2(r * .5f, y), r * .5f, 0, Mathf.Pi, 10, new Color(.45f, .75f, 1f), w, true); }
                break;
            case "relic":
                DrawColoredPolygon(new[] { c + new Vector2(-r * .5f, -r * .9f), c + new Vector2(r * .5f, -r * .9f), c + new Vector2(r * .8f, r * .1f), c + new Vector2(r * .45f, r * .9f), c + new Vector2(-r * .45f, r * .9f), c + new Vector2(-r * .8f, r * .1f) }, new Color(.75f, .52f, .32f));
                DrawLine(c + new Vector2(-r * .6f, -r * .1f), c + new Vector2(r * .6f, -r * .1f), dk, w); DrawLine(c + new Vector2(-r * .2f, r * .3f), c + new Vector2(r * .3f, r * .6f), dk, w * .8f); break;
            case "jump":
                DrawLine(c + new Vector2(-r, r * .8f), c + new Vector2(r, r * .8f), dk, w);
                DrawArc(c + new Vector2(0, r * .8f), r * .9f, Mathf.Pi, Mathf.Tau, 16, k, w, true);
                DrawColoredPolygon(new[] { c + new Vector2(r * .9f, r * .8f), c + new Vector2(r * .55f, r * .35f), c + new Vector2(r * 1.15f, r * .4f) }, k); break;
            case "sneak":
                DrawArc(c + new Vector2(0, r * .2f), r * .8f, Mathf.Pi, Mathf.Tau, 16, k, w, true); DrawCircle(c + new Vector2(0, -r * .1f), r * .22f, k);
                DrawLine(c + new Vector2(-r, r * .5f), c + new Vector2(r, r * .5f), dk, w); break;
            case "climb":
                DrawLine(c + new Vector2(-r * .5f, -r), c + new Vector2(-r * .5f, r), k, w); DrawLine(c + new Vector2(r * .5f, -r), c + new Vector2(r * .5f, r), k, w);
                for (int i = 0; i < 4; i++) { float y = -r * .75f + i * r * .5f; DrawLine(c + new Vector2(-r * .5f, y), c + new Vector2(r * .5f, y), k, w * .8f); }
                break;
            case "horse":
                DrawColoredPolygon(new[] { c + new Vector2(-r * .7f, r * .9f), c + new Vector2(-r * .6f, -r * .1f), c + new Vector2(-r * .1f, -r * .9f), c + new Vector2(r * .7f, -r * .5f), c + new Vector2(r * .5f, -r * .2f), c + new Vector2(0, -r * .3f), c + new Vector2(r * .5f, r * .9f) }, new Color(.62f, .45f, .3f)); break;
            default:
            {
                string t = Letter.Length > 0 ? Letter[..1].ToUpperInvariant() : "?"; var f = ThemeDB.FallbackFont; int fs = (int)(s * .5f);
                var ts = f.GetStringSize(t, HorizontalAlignment.Left, -1, fs); DrawString(f, c + new Vector2(-ts.X / 2f, fs * .36f), t, HorizontalAlignment.Left, -1, fs, k); break;
            }
        }
    }
}

/// <summary>
/// The Life skills tab of the Character window (2026-12-06): on the left every skill in four sections (gathering, crafting, adventure,
/// actions), each a row with its icon, level and XP bar; on the right the chosen skill: level, XP bar, how to train it, what it gives now,
/// the next milestone perk and all its milestones (every 10 levels). Also the level-up toast (with a fanfare) and the bonus texts.
/// For the autoplay bot: DevLifeRows reads the same numbers the panel shows (panel name "life").
/// </summary>
public partial class Ui
{
    static string _lifeSel = "mining";
    /// <summary>Dev / bot: choose the skill the Life skills tab shows on the right.</summary>
    public static void DevLifeSel(string id) { if (LifeSkills.Defs.ContainsKey(id)) _lifeSel = id; }
    static Color LifeGroupCol(string g) => g switch { "gather" => new Color(.55f, .85f, .45f), "craft" => new Color(.95f, .65f, .3f), "adventure" => new Color(.7f, .6f, 1f), _ => new Color(.55f, .8f, .95f) };
    static LifeIcon MakeLifeIcon(string id, float size)
    {
        var def = LifeSkills.Defs[id];
        return new LifeIcon { Icon = def.Icon, Letter = def.Name, Col = LifeGroupCol(def.Group), CustomMinimumSize = new Vector2(size, size), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
    }
    static ProgressBar LifeBar(string group, int into, int need, float h)
    {
        var bar = new ProgressBar { MinValue = 0, MaxValue = Math.Max(1, need), Value = need > 0 ? into : 1, ShowPercentage = false, CustomMinimumSize = new Vector2(0, h), MouseFilter = Control.MouseFilterEnum.Ignore };
        bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = LifeGroupCol(group), CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 });
        bar.AddThemeStyleboxOverride("background", new StyleBoxFlat { BgColor = new Color(0, 0, 0, .55f), CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 });
        return bar;
    }

    // ---------------------------------------------------------------- the Life skills tab
    public void OpenLifeSkills()
    {
        LifeSkills.Load(); var d = Game.D; if (!LifeSkills.Defs.ContainsKey(_lifeSel)) _lifeSel = LifeSkills.Order.Count > 0 ? LifeSkills.Order[0] : "";
        var v = Frame("life", "Character", new Vector2(CharW, CharH), OpenLifeSkills); HideInfo();
        CharTabs(v, "life");
        int total = 0; foreach (var id in LifeSkills.Order) total += LifeSkills.Level(d, id);
        var sum = Row(v, $"Total life level {total}   ·   {LifeSkills.Order.Count} skills   ·   everything you do trains a skill; every 10 levels a skill gives a milestone perk", Dim, 13);
        sum.TooltipText = "Skills grow from real progress only: distance moved, jumps that go somewhere, blocks dug and placed, kills, finds, crafts, trades, songs, discoveries. Repeating one thing quickly gives less and less (diminishing returns per minute).";
        sum.MouseFilter = Control.MouseFilterEnum.Stop;
        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 12); v.AddChild(cols);

        // ---- left: the skills in their sections, two to a row
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(520, 0) }; cols.AddChild(left);
        var sc = Scroll(left, 360); sc.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled; var list = Inner(sc); list.AddThemeConstantOverride("separation", 4);
        foreach (var (grp, title) in LifeSkills.Groups)
        {
            var ids = LifeSkills.Order.Where(i => LifeSkills.Defs[i].Group == grp).ToList(); if (ids.Count == 0) continue;
            Lbl(title, 13, LifeGroupCol(grp), list);
            var grid = new GridContainer { Columns = 2, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; grid.AddThemeConstantOverride("h_separation", 6); grid.AddThemeConstantOverride("v_separation", 4); list.AddChild(grid);
            foreach (var id in ids) LifeListRow(grid, d, id);
        }

        // ---- right: the chosen skill
        var right = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        right.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(.05f, .045f, .04f, .7f), BorderColor = Line with { A = .5f }, BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1, ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 8, ContentMarginBottom = 8 });
        cols.AddChild(right);
        if (_lifeSel != "") LifeDetail(right, d, _lifeSel);
    }
    /// <summary>One skill in the list: a flat button (mouse or pad) with its icon, name, level and XP bar; pressing it shows it on the right.</summary>
    void LifeListRow(Node parent, PlayerStats d, string id)
    {
        var def = LifeSkills.Defs[id]; int lv = LifeSkills.Level(d, id), gem = LifeSkills.GemLevels(id); var (into, need) = LifeSkills.Into(d, id); bool sel = id == _lifeSel;
        var b = new Button { Flat = false, FocusMode = Control.FocusModeEnum.All, CustomMinimumSize = new Vector2(250, 40), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, TooltipText = $"{def.Name}: {def.Desc}" };
        StyleBoxFlat Sb(float a, Color border, int bw) => new() { BgColor = new Color(.05f, .045f, .04f, a), BorderColor = border, BorderWidthLeft = bw, BorderWidthRight = bw, BorderWidthTop = bw, BorderWidthBottom = bw, ContentMarginLeft = 6, ContentMarginRight = 6, ContentMarginTop = 3, ContentMarginBottom = 3, CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3, CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3 };
        var norm = Sb(.7f, sel ? Gold : Line with { A = .4f }, sel ? 2 : 1); var hov = Sb(.9f, Gold, sel ? 2 : 1);
        b.AddThemeStyleboxOverride("normal", norm); b.AddThemeStyleboxOverride("pressed", norm); b.AddThemeStyleboxOverride("hover", hov); b.AddThemeStyleboxOverride("focus", hov);
        string sid = id; b.MouseEntered += Sfx.UiHover; b.Pressed += () => { Sfx.Play("click"); _lifeSel = sid; OpenLifeSkills(); };
        parent.AddChild(b);
        var h = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore }; h.AddThemeConstantOverride("separation", 6); h.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); h.OffsetLeft = 6; h.OffsetRight = -6; h.OffsetTop = 3; h.OffsetBottom = -3; b.AddChild(h);
        h.AddChild(MakeLifeIcon(id, 30));
        var mid = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center }; mid.AddThemeConstantOverride("separation", 1); h.AddChild(mid);
        var top = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore }; top.AddThemeConstantOverride("separation", 4); mid.AddChild(top);
        var nl = Lbl(def.Name, 14, sel ? Gold : Parch, top); nl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; nl.ClipText = true;
        Lbl(gem > 0 ? $"{lv} (+{gem})" : lv.ToString(), 15, GoldC.Lightened(.25f), top);
        mid.AddChild(LifeBar(def.Group, into, need, 5));
    }
    /// <summary>The right side: the chosen skill in full.</summary>
    void LifeDetail(Node parent, PlayerStats d, string id)
    {
        var def = LifeSkills.Defs[id]; int lv = LifeSkills.Level(d, id), gem = LifeSkills.GemLevels(id), eff = lv + gem, max = LifeSkills.Max(id); var (into, need) = LifeSkills.Into(d, id);
        var v = new VBoxContainer(); v.AddThemeConstantOverride("separation", 4); parent.AddChild(v);
        var head = new HBoxContainer(); head.AddThemeConstantOverride("separation", 10); v.AddChild(head);
        head.AddChild(MakeLifeIcon(id, 48));
        var hv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; hv.AddThemeConstantOverride("separation", 0); head.AddChild(hv);
        Lbl(def.Name, 22, LifeGroupCol(def.Group).Lightened(.2f), hv);
        Lbl($"Level {lv} of {max}" + (gem > 0 ? $"   (+{gem} from gems: counts as {eff})" : ""), 15, Gold, hv);
        v.AddChild(LifeBar(def.Group, into, need, 10));
        Lbl(need > 0 ? $"{into} / {need} xp to level {lv + 1}" : "Highest level reached", 12, Dim, v);
        Row(v, def.Desc, Parch, 13);
        if (def.How != "") Row(v, "Train it: " + def.How, new Color(.75f, .82f, .95f), 13);
        var m = LifeSkills.Mods(id, eff);
        Row(v, "Now: " + (m.Count == 0 ? def.Perk + " (from level 2)" : string.Join(", ", m.Select(kv => BonusText(kv.Key, kv.Value)))), m.Count == 0 ? Dim : new Color(.7f, .9f, .7f), 13);
        var next = LifeSkills.NextMilestone(id, eff);
        Row(v, next != null ? $"Next perk at level {next.Lv}: {next.Text}" : def.Ms.Count > 0 ? "Every milestone perk reached." : "", UiTheme.Highlight, 14);
        if (def.Ms.Count == 0) return;
        Lbl("MILESTONES", 12, Dim, v);
        foreach (var st in def.Ms)
        {
            bool got = eff >= st.Lv; var r = new HBoxContainer(); r.AddThemeConstantOverride("separation", 8); v.AddChild(r);
            var ll = Lbl($"Lv {st.Lv}", 13, got ? Gold : Dim, r); ll.CustomMinimumSize = new Vector2(44, 0);
            var tl = Lbl((got ? "" : "locked: ") + st.Text, 13, got ? new Color(.75f, .95f, .75f) : Dim, r); tl.AutowrapMode = TextServer.AutowrapMode.WordSmart; tl.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }
    }

    /// <summary>For the autoplay bot (scripts/dev/AutoPlay*.cs): every skill as the Life skills tab shows it (section, level, XP into the
    /// level and needed, gem levels, the next milestone text). Read only.</summary>
    public static List<(string Id, string Name, string Group, int Level, int Gem, int Into, int Need, string Next)> DevLifeRows()
    {
        LifeSkills.Load(); var d = Game.D; var l = new List<(string, string, string, int, int, int, int, string)>();
        foreach (var id in LifeSkills.Order)
        {
            var def = LifeSkills.Defs[id]; int lv = LifeSkills.Level(d, id), gem = LifeSkills.GemLevels(id); var (into, need) = LifeSkills.Into(d, id);
            var nx = LifeSkills.NextMilestone(id, lv + gem); l.Add((id, def.Name, def.Group, lv, gem, into, need, nx != null ? $"level {nx.Lv}: {nx.Text}" : ""));
        }
        return l;
    }

    // ---------------------------------------------------------------- the level-up toast
    VBoxContainer? _lifeToasts;
    /// <summary>A life skill went up (LifeSkills.Gain): a toast at the top right with the skill's icon, its new level and the perk reached
    /// (a milestone) or the next one; it fades after a few seconds. The fanfare is played by Gain. At most four at once.</summary>
    public void LifeToast(string id, int lv, LifeSkills.Milestone? hit)
    {
        LifeSkills.Load(); if (!LifeSkills.Defs.TryGetValue(id, out var def)) return;
        if (_lifeToasts == null || !IsInstanceValid(_lifeToasts))
        {
            _lifeToasts = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Begin }; _lifeToasts.AddThemeConstantOverride("separation", 6);
            _lifeToasts.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight); _lifeToasts.OffsetLeft = -360; _lifeToasts.OffsetRight = -20; _lifeToasts.OffsetTop = 150; _lifeToasts.GrowHorizontal = Control.GrowDirection.Begin;
            AddChild(_lifeToasts);
        }
        while (_lifeToasts.GetChildCount() >= 4) { var old = _lifeToasts.GetChild(0); _lifeToasts.RemoveChild(old); old.QueueFree(); }
        var col = LifeGroupCol(def.Group);
        var pc = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(340, 0), Modulate = new Color(1, 1, 1, 0) };
        pc.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(.05f, .045f, .04f, .9f), BorderColor = hit != null ? Gold : col, BorderWidthLeft = hit != null ? 3 : 2, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1, CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6, ContentMarginLeft = 10, ContentMarginRight = 12, ContentMarginTop = 6, ContentMarginBottom = 6 });
        var h = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore }; h.AddThemeConstantOverride("separation", 10); pc.AddChild(h);
        h.AddChild(MakeLifeIcon(id, 40));
        var tv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore }; tv.AddThemeConstantOverride("separation", 0); h.AddChild(tv);
        Lbl($"{def.Name.ToUpperInvariant()}  {lv}", 19, hit != null ? Gold : col.Lightened(.3f), tv);
        var nx = hit == null ? LifeSkills.NextMilestone(id, lv + LifeSkills.GemLevels(id)) : null;
        string line = hit != null ? "Milestone perk: " + hit.Text : nx != null ? $"Next perk at {nx.Lv}: {nx.Text}" : "Level up!";
        var l2 = Lbl(line, 13, hit != null ? new Color(.8f, 1f, .75f) : Dim, tv); l2.AutowrapMode = TextServer.AutowrapMode.WordSmart; l2.CustomMinimumSize = new Vector2(260, 0);
        _lifeToasts.AddChild(pc);
        LastNote = $"{def.Name} level {lv}!"; LastNoteMs = Time.GetTicksMsec();   // (the bots read the last note)
        var tw = pc.CreateTween(); tw.TweenProperty(pc, "modulate:a", 1f, .25f); tw.TweenInterval(hit != null ? 5f : 3.2f); tw.TweenProperty(pc, "modulate:a", 0f, .5f);
        tw.TweenCallback(Callable.From(() => { if (IsInstanceValid(pc)) pc.QueueFree(); }));
    }

    /// <summary>A life-stage key as a short readable bonus.</summary>
    static string BonusText(string k, float v) => k switch
    {
        "digP" => $"+{v:0.#}% dig speed", "chopP" => $"+{v:0.#}% chop speed", "gatherSpeedP" => $"+{v:0.#}% gather speed",
        "mineDropChance" or "chopExtraChance" or "gatherExtraChance" => $"{v:0.#}% chance of one more", "mineGemChance" => $"{v:0.##}% gem chance",
        "fishEase" => $"+{v:0.#}% reel zone", "fishLuck" => $"+{v:0.##} catch levels (whole ones count)", "foodP" => $"+{v:0.#}% food strength", "foodDurP" => $"+{v:0.#}% food duration",
        "foodDoubleChance" => $"{v:0.#}% double portion", "craftSaveChance" => $"{v:0.#}% material back", "smithCost" => $"{v:0.#}% honing price",
        "lockW" => $"+{v:0.#}% sweet spot", "lockStrainP" => $"+{v:0.#}% pick strength", "jumpP" => $"+{v:0.#}% jump height", "move" => $"+{v:0.##}% move speed",
        "stRegenP" => $"+{v:0.#}% stamina regen", "sprintCost" => $"{v:0.#}% sprint stamina", "st" => $"+{v:0.#} stamina", "swimP" => $"+{v:0.#}% swim speed",
        "breathP" => $"+{v:0.#}% breath", "sneakP" => $"+{v:0.#}% sneak speed", "stealthP" => $"-{100 - 100 / (1 + v / 100f):0.#}% notice range", "climbP" => $"+{v:0.#}% climb speed",
        "rideP" => $"+{v:0.#}% mount speed", "block" => $"+{v:0.#}% block",
        "farmYieldChance" => $"{v:0.#}% extra produce", "farmGrowP" => $"+{v:0.#}% crop growth",
        "huntExtraChance" => $"{v:0.#}% one more skin or meat", "huntTrophy" => $"{v:0.#}% trophy chance", "relicChance" => $"+{v:0.##}% relic chance",
        "relicTier" => v >= 2 ? "finds: shards, coins and idols" : v >= 1 ? "finds: shards and coins" : "finds: shards",
        "buildSaveChance" => $"{v:0.#}% free blocks", "tameP" => $"+{v:0.#}% catch chance", "boatP" => $"+{v:0.#}% boat speed", "musicTip" => $"{v:0.#}% tip chance",
        "sellP" => $"+{v:0.#}% when selling", "buyCost" => $"{v:0.#}% buying prices", "exploreGold" => $"+{v:0} gold per discovery",
        "weaponSmithQ" => $"+{v:0.#}% weapon quality", "armorSmithQ" => $"+{v:0.#}% armour quality",
        _ when k.EndsWith("SaveChance") => $"{v:0.#}% material back", _ when k.EndsWith("ExtraChance") => $"{v:0.#}% one more made",
        _ => $"{k} {v:+0.##;-0.##}",
    };
}
