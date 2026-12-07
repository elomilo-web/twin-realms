using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// Skills menu (L). Left: every skill as an icon tile (rank pips, hotbar key, lock), grouped by class and skill tree path, then by
/// tier (data/skill_paths.json: a tier opens with enough skill tree points in the path), with filters and a search box, and the
/// hotbar below it (click a key to put the selected skill there). Right: the selected skill's card: numbers, learn / rank up, and its
/// rune slots (click a slot, then a rune from the pack; or drag a rune onto a slot). Runes are carved at a Rune Table (SkillRunes.cs).
/// Built to hold many more skills than it has: the grid scrolls and filters instead of listing everything as rows of text.
/// </summary>
public partial class Ui
{
    static string _selSkill = "", _skillFilter = "all", _skillSearch = "";
    static int _openSocket = -1;
    InfoTip? _info;

    void Info(Vector2 at, string title, Color tc, IEnumerable<(string, Color, int)> lines, float width = 300)
    {
        if (_info == null || !IsInstanceValid(_info)) { _info = new InfoTip(); AddChild(_info); }
        _info.Show(at, title, tc, lines, width);
    }
    void HideInfo() { if (_info != null && IsInstanceValid(_info)) _info.Visible = false; }

    static Label Chip(Node parent, string text, bool hot)
    {
        var pc = new PanelContainer(); pc.AddThemeStyleboxOverride("panel", UiTheme.Box(hot ? UiTheme.Highlight with { A = .16f } : UiTheme.Button, hot ? UiTheme.Highlight : UiTheme.AccentSoft, 1, 10, 3, 0)); parent.AddChild(pc);
        var l = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore }; l.AddThemeFontSizeOverride("font_size", 15); l.AddThemeColorOverride("font_color", hot ? UiTheme.Highlight : UiTheme.Text); pc.AddChild(l); return l;
    }

    /// <summary>Smoky gothic panel style shared by the skill menus.</summary>
    internal static StyleBox GothPanel(Color? border = null, int pad = 10) => UiTheme.Box(new Color(.05f, .045f, .04f, .9f), border ?? UiTheme.AccentSoft, 1, 14, pad, 0);

    /// <summary>A framed row/card with a coloured border; returns the HBox to fill.</summary>
    internal static HBoxContainer CardRow(Control parent, Color band, bool sel = false)
    {
        var pc = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        pc.AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(.05f, .045f, .04f, .92f), sel ? UiTheme.Highlight : band with { A = .6f }, sel ? 2 : 1, 8, 5, 0));
        var hb = new HBoxContainer(); hb.AddThemeConstantOverride("separation", 8); pc.AddChild(hb); parent.AddChild(pc); return hb;
    }
    static string Pips(int rank, int max) => string.Concat(Enumerable.Range(0, max).Select(i => i < rank ? "◆" : "◇"));

    static bool SkillShown(SkillDef k, string filter, string search)
    {
        var d = Game.D; bool known = d.Skills.ContainsKey(k.Id);
        bool f = filter switch
        {
            "spell" => k.Tags.Contains("spell"), "attack" => !k.Tags.Contains("spell"), "learned" => known,
            "learn" => !known && d.Level >= k.Req && ClassSkills.Need(d, k.Id) <= 0,
            "mine" => known || ClassSkills.Of(k.Id) is not { } pl || pl.Class == d.Class || ClassSkills.PathPoints(d, pl.Path) > 0, _ => true,
        };
        if (!f) return false;
        if (search == "") return true;
        var s = search.ToLowerInvariant();
        return k.Name.ToLowerInvariant().Contains(s) || k.Desc.ToLowerInvariant().Contains(s) || k.Tags.Exists(t => t.Contains(s)) || k.Type.Contains(s);
    }

    public void OpenSkills()
    {
        var d = Game.D; Skills.GrantStarting(d);
        if (_selSkill == "" || Skills.Get(_selSkill) == null) { _selSkill = d.Bar.Length > 0 && !string.IsNullOrEmpty(d.Bar[0]) ? d.Bar[0] : "fire"; _openSocket = -1; }
        var v = Frame("skills", "Skills", new Vector2(920, 592), OpenSkills); HideInfo();   // 2026-12-07 mockup (F-41 had 1080 x 590)

        // ---- top bar: filters, then the other skill menus right after them, then search (2026-12-07 mockup: the points chip is gone,
        // Macros and the other menus follow the filters)
        var top = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; v.AddChild(top); top.AddThemeConstantOverride("h_separation", 6); top.AddThemeConstantOverride("v_separation", 4);
        var filters = new[] { ("all", "All"), ("mine", "My paths"), ("spell", "Spells"), ("attack", "Weapon skills"), ("learned", "Learned"), ("learn", "Can learn") };
        PadTabs(filters.Select(f => ((Action)(() => { _skillFilter = f.Item1; OpenSkills(); }), _skillFilter == f.Item1)));   // LB / RB step through the filters
        foreach (var (id, label) in filters)
        {
            string fid = id; var b = Btn(label, () => { _skillFilter = fid; OpenSkills(); }, true); b.CustomMinimumSize = new Vector2(0, UiTheme.CtlH);
            if (_skillFilter == id) { b.AddThemeColorOverride("font_color", UiTheme.Highlight); b.AddThemeStyleboxOverride("normal", UiTheme.Box(UiTheme.ButtonHover, UiTheme.Highlight, 1, 10, 4, 0)); }
            top.AddChild(b);
        }
        top.AddChild(new Control { CustomMinimumSize = new Vector2(10, 0), MouseFilter = Control.MouseFilterEnum.Ignore });
        top.AddChild(Btn($"Macros ({Inputs.KeyOf(Inputs.Macro1)} / {Inputs.KeyOf(Inputs.Macro2)})", OpenMacros, true));
        top.AddChild(Btn($"Skill tree ({Inputs.KeyOf(Inputs.Tree)})", OpenTree, true));
        top.AddChild(Btn($"Skill runes ({Inputs.KeyOf(Inputs.ModsUi)})", OpenMods, true));
        var search = new LineEdit { Text = _skillSearch, PlaceholderText = "Search skills...", CustomMinimumSize = new Vector2(150, UiTheme.CtlH) }; top.AddChild(search);
        { var sh = Lbl("Spellcraft: at a Skill Crafting Table", UiTheme.Tiny, Dim, top); sh.VerticalAlignment = VerticalAlignment.Center; sh.CustomMinimumSize = new Vector2(0, UiTheme.CtlH); sh.MouseFilter = Control.MouseFilterEnum.Stop; sh.TooltipText = "Spells and skills of your own are crafted only at a Skill Crafting Table: one stands at Dorrin's forge in Oakhaven, or craft one at a crafting table and place it in build mode."; }
        top.AddChild(Btn($"Basic attacks ({Inputs.KeyOf(Inputs.AttacksUi)})", () => OpenAttacks(null), true));

        var cols = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; cols.AddThemeConstantOverride("separation", 16); v.AddChild(cols);

        // ---- left: the skill grid and the hotbar
        var left = new VBoxContainer { CustomMinimumSize = new Vector2(280, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1f }; left.AddThemeConstantOverride("separation", 6); cols.AddChild(left);
        var gs = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 200), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; left.AddChild(gs);
        var grid = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; grid.AddThemeConstantOverride("separation", 4); gs.AddChild(grid);
        var tiles = new List<(SkillTile t, SkillDef k)>();
        // sections (data/skill_paths.json): the hero's own class first, then the general skills, then every other class; each by tier
        var sections = new List<(Control box, List<(Control row, List<SkillTile> ts)> rows)>();
        SkillTile Tile(SkillDef k)
        {
            bool known = d.Skills.TryGetValue(k.Id, out var st); string id = k.Id; int key = Array.IndexOf(d.Bar, id); int need = known ? 0 : ClassSkills.Need(d, id);
            var t = new SkillTile
            {
                Icon = Icons.ForSkill(k), Known = known, Rank = st?.Rank ?? 0, MaxRank = Skills.MaxRank, Key = known ? key : -1, Selected = id == _selSkill, Tint = Dmg.TypeColor(k.Type),
                Locked = !known && (d.Level < k.Req || need > 0), CanLearn = !known && d.Level >= k.Req && need <= 0 && d.RankPts >= k.Cost,
                Corner = known ? "" : need > 0 ? $"+{need} path" : d.Level < k.Req ? $"Lv {k.Req}" : $"{k.Cost} pt",
                CustomMinimumSize = new Vector2(60, 60), Visible = SkillShown(k, _skillFilter, _skillSearch),
            };
            t.Click = () => { _selSkill = id; _openSocket = -1; OpenSkills(); };
            if (known) t.RightClick = () => UnRank(id);   // right-click: take a rank off (at rank 1: unlearn it)
            t.Hover = (on, at) => { if (on) Info(at, k.Name, Dmg.TypeColor(k.Type).Lerp(Colors.White, .4f), SkillTipLines(k)); else HideInfo(); };
            tiles.Add((t, k)); return t;
        }
        void Section(string title, Color col, IEnumerable<(string label, Color lc, List<SkillDef> ks)> tiers)
        {
            var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; box.AddThemeConstantOverride("separation", 2); grid.AddChild(box);
            var hl = Lbl(title, 14, col, box); hl.ClipText = true;
            box.AddChild(new ColorRect { Color = col with { A = .45f }, CustomMinimumSize = new Vector2(0, 1), MouseFilter = Control.MouseFilterEnum.Ignore });
            var rows = new List<(Control, List<SkillTile>)>();
            foreach (var (label, lc, ks) in tiers)
            {
                if (ks.Count == 0) continue;
                var row = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; row.AddThemeConstantOverride("separation", 2); box.AddChild(row);
                if (label != "") Lbl(label, 12, lc, row);
                var flow = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; flow.AddThemeConstantOverride("h_separation", 6); flow.AddThemeConstantOverride("v_separation", 6); row.AddChild(flow);
                var ts = new List<SkillTile>(); foreach (var k in ks) { var t = Tile(k); flow.AddChild(t); ts.Add(t); }
                rows.Add((row, ts));
            }
            sections.Add((box, rows));
        }
        void ClassSection(ClassSkills.Group g)
        {
            int pts = ClassSkills.PathPoints(d, g.Path); string pn = ClassSkills.PathName(g.Path); bool mine = g.Class == d.Class;
            var tiers = new List<(string, Color, List<SkillDef>)>();
            for (int i = 0; i < g.Tiers.Count; i++)
            {
                int want = ClassSkills.TierPoints(i); if (i == 0 && !mine) want = Math.Max(want, ClassSkills.CrossOpen);
                bool open = pts >= want;
                tiers.Add((i == 0 && want == 0 ? "Tier 1  ·  open to the class" : $"Tier {i + 1}  ·  {want} points in {pn}" + (open ? "" : $"  (spend {want - pts} more)"), open ? UiTheme.Accent : new Color(1f, .62f, .5f), g.Tiers[i].Select(Skills.Get).OfType<SkillDef>().ToList()));
            }
            Section($"{Classes.Get(g.Class).Name.ToUpper()}{(mine ? "  (your class)" : "")}   ·   {pn} path: {pts} point{(pts == 1 ? "" : "s")}", ClassSkills.PathColor(g.Path).Lerp(Colors.White, .25f), tiers);
        }
        ClassSkills.Load();
        foreach (var g in ClassSkills.Groups) if (g.Class == d.Class) ClassSection(g);
        {
            var gen = Skills.All.Where(k => ClassSkills.Of(k.Id) == null).ToList();
            Section(ClassSkills.GeneralName.ToUpper(), UiTheme.Highlight, new[] { ("", UiTheme.Dim, gen.Where(k => ClassSkills.General.Contains(k.Id)).ToList()), ("Your own: crafted spells and forms", UiTheme.Dim, gen.Where(k => !ClassSkills.General.Contains(k.Id)).ToList()) });
        }
        foreach (var g in ClassSkills.Groups) if (g.Class != d.Class) ClassSection(g);
        void Refresh(string s)
        {
            foreach (var (t, k) in tiles) t.Visible = SkillShown(k, _skillFilter, s);
            foreach (var (box, rows) in sections) { bool any = false; foreach (var (row, ts) in rows) { bool v2 = ts.Exists(t => t.Visible); row.Visible = v2; any |= v2; } box.Visible = any; }
        }
        Refresh(_skillSearch);
        // the search filters live (rebuilding the menu would take the focus off the search box)
        search.TextChanged += s => { _skillSearch = s; Refresh(s); };

        // F-41: the two-line how-to under this header is its tooltip now (the hotbar tiles' own cards say the same)
        var hbh = Header("Hotbar  [?]", left); hbh.MouseFilter = Control.MouseFilterEnum.Stop; hbh.TooltipText = "Click a key to put the selected skill on it.\nRight-click a learned skill to remove a rank.";
        var bar = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; bar.AddThemeConstantOverride("separation", 6); left.AddChild(bar);
        bool selKnown = d.Skills.ContainsKey(_selSkill);
        for (int i = 0; i < 6; i++)
        {
            int slot = i; var bk = Skills.Get(d.Bar[i] ?? "");
            var t = new SkillTile { Icon = bk != null ? Icons.ForSkill(bk) : "", Known = bk != null, Rank = bk != null && d.Skills.TryGetValue(bk.Id, out var bs) ? bs.Rank : 0, MaxRank = Skills.MaxRank, Key = i, Selected = d.Bar[i] == _selSkill && selKnown, CustomMinimumSize = new Vector2(46, 58), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Tint = bk != null ? Dmg.TypeColor(bk.Type) : UiTheme.Accent };
            t.Click = () =>
            {
                if (!d.Skills.ContainsKey(_selSkill)) { Note("Learn the skill first", new Color(1, .6f, .5f)); return; }
                int was = Array.IndexOf(d.Bar, _selSkill); if (was >= 0) d.Bar[was] = d.Bar[slot]; d.Bar[slot] = _selSkill; Game.Notify(); OpenSkills();
            };
            if (bk != null) { string bid = bk.Id; t.RightClick = () => UnRank(bid); }
            t.Hover = (on, at) => { if (on && bk != null) Info(at, $"Key {slot + 1}: {bk.Name}", Colors.White, new[] { ("Click to put " + (Skills.Get(_selSkill)?.Name ?? "the selected skill") + " here instead.", UiTheme.Dim, 13), ("Right-click: remove a rank (at rank 1, unlearn it).", UiTheme.Dim, 12) }); else HideInfo(); };
            bar.AddChild(t);
        }

        // ---- right: the selected skill
        var right = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.25f }; right.AddThemeConstantOverride("separation", 6); cols.AddChild(right);
        SkillCard(right);
    }

    /// <summary>Right-click a learned skill: one rank off, or unlearn it at rank 1 (Skills.RankDown).</summary>
    void UnRank(string id)
    {
        var err = Skills.RankDown(id, out var done);
        if (err != null) { Note(err, new Color(1, .6f, .5f)); return; }
        Note(done, UiTheme.Highlight); Game.Notify(); Game.Save(); OpenSkills();
    }

    static List<(string, Color, int)> SkillTipLines(SkillDef k)
    {
        var d = Game.D; var l = new List<(string, Color, int)>();
        l.Add((string.Join(" · ", k.Tags) + "  ·  " + k.Type, Dmg.TypeColor(k.Type).Lerp(UiTheme.Dim, .3f), 12));
        l.Add((k.Desc, Colors.White, 14));
        var c = Skills.Compute(k.Id);
        var nums = new List<string>();
        if (k.Kind != "heal" && k.Kind != "buff") nums.Add($"{c.Dmg:0} damage" + (c.Count > 1 ? $" x{c.Count}" : ""));
        if (c.Mp > 0) nums.Add($"{c.Mp:0} mana"); if (c.St > 0) nums.Add($"{c.St:0} stamina"); nums.Add($"{c.Cd:0.#} s cooldown");
        l.Add((string.Join("   ", nums), UiTheme.Highlight, 13));
        if (k.Kind != "heal" && k.Kind != "buff" && c.Dmg > 0) l.Add(($"Your hit: ~{DamageMath.SkillHit(c):0} {k.Type} before enemy armor ({DamageMath.SkillScaling(k, d)})", new Color(.88f, .92f, 1f), 12));   // DamageMath.cs
        if (ClassSkills.Of(k.Id) is { } pl) l.Add(($"{Classes.Get(pl.Class).Name}  ·  {ClassSkills.PathName(pl.Path)} path, tier {pl.Tier + 1}", ClassSkills.PathColor(pl.Path).Lerp(Colors.White, .3f), 12));
        if (d.Skills.TryGetValue(k.Id, out var st)) l.Add(($"Rank {st.Rank}/{Skills.MaxRank}" + (st.Sup.Exists(s => s != "") ? "   ·   runes: " + string.Join(", ", st.Sup.Where(s => s != "").Select(s => Skills.Sup(s)?.Name ?? s)) : ""), UiTheme.Accent, 12));
        else if (d.Level < k.Req) l.Add(($"Unlocks at level {k.Req}", new Color(1f, .6f, .5f), 12));
        else if (ClassSkills.LockWhy(d, k.Id) is { } why) l.Add((why + " to unlock it", new Color(1f, .6f, .5f), 12));
        else l.Add(($"Click, then Learn ({k.Cost} skill point)", UiTheme.Highlight, 12));
        return l;
    }

    void SkillCard(VBoxContainer box)
    {
        var d = Game.D; var sk = Skills.Get(_selSkill)!; bool learned = d.Skills.TryGetValue(sk.Id, out var ss);
        var card = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; card.AddThemeStyleboxOverride("panel", GothPanel(Dmg.TypeColor(sk.Type) with { A = .6f })); box.AddChild(card);
        var v = new VBoxContainer(); v.AddThemeConstantOverride("separation", UiTheme.RowGap); card.AddChild(v);

        // header: icon, name, tags; learn / rank up on the right
        var head = new HBoxContainer(); head.AddThemeConstantOverride("separation", 12); v.AddChild(head);
        head.AddChild(new IconBox { Icon = Icons.ForSkill(sk), CustomMinimumSize = new Vector2(48, 48), SizeFlagsVertical = Control.SizeFlags.ShrinkBegin });
        var hv = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; hv.AddThemeConstantOverride("separation", 0); head.AddChild(hv);
        Lbl(sk.Name.ToUpper(), 19, UiTheme.Title, hv);
        Lbl(string.Join("  ·  ", sk.Tags) + "     " + sk.Type + " damage", 13, Dmg.TypeColor(sk.Type).Lerp(UiTheme.Dim, .25f), hv);
        if (ClassSkills.Of(sk.Id) is { } place)
        {
            int pts = ClassSkills.PathPoints(d, place.Path), want = ClassSkills.TierPoints(place.Tier);
            Lbl($"{Classes.Get(place.Class).Name}  ·  {ClassSkills.PathName(place.Path)} path, tier {place.Tier + 1}" + (want > 0 ? $"  (needs {want} points; you have {pts})" : ""), 13, ClassSkills.PathColor(place.Path).Lerp(Colors.White, .3f), hv);
        }
        var act = new VBoxContainer(); act.AddThemeConstantOverride("separation", 2); head.AddChild(act);
        if (!learned)
        {
            var pathWhy = ClassSkills.LockWhy(d, sk.Id);
            var lb = Btn(d.Level < sk.Req ? $"Unlocks at level {sk.Req}" : pathWhy ?? $"Learn  ({sk.Cost} of your {d.RankPts} pt)",() => Do(Skills.Unlock(sk.Id), "Learned " + sk.Name)); lb.Disabled = d.Level < sk.Req || pathWhy != null || d.RankPts < sk.Cost; lb.CustomMinimumSize = new Vector2(130, 30); act.AddChild(lb);
            if (pathWhy != null) { lb.TooltipText = "Take nodes of this path in the skill tree (" + Inputs.KeyOf(Inputs.Tree) + "). Skills you already know are always kept."; act.AddChild(Btn($"Skill tree ({Inputs.KeyOf(Inputs.Tree)})", OpenTree, true)); }
        }
        else
        {
            var rb = Btn(ss!.Rank >= Skills.MaxRank ? "Max rank" : $"Rank up  (1 pt)", () => Do(Skills.RankUp(sk.Id), sk.Name + " ranked up")); rb.Disabled = ss.Rank >= Skills.MaxRank || d.RankPts < 1; rb.CustomMinimumSize = new Vector2(130, 30); act.AddChild(rb);
            Lbl(Pips(ss.Rank, Skills.MaxRank) + $"  {ss.Rank}/{Skills.MaxRank}", 16, UiTheme.Accent, act);
            Lbl($"+{Skills.RankP:0}% damage per rank", 14, UiTheme.Highlight, act);
        }
        var desc = Row(v, sk.Desc, Colors.White, 15); desc.CustomMinimumSize = new Vector2(200, 0);

        // numbers: three label/value pairs per row
        var c = Skills.Compute(sk.Id);
        var grid = new GridContainer { Columns = 4, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; grid.AddThemeConstantOverride("h_separation", 12); grid.AddThemeConstantOverride("v_separation", 2); v.AddChild(grid);
        void Stat(string n, string val) { Lbl(n, 14, Dim, grid); Lbl(val, 14, Colors.White, grid).CustomMinimumSize = new Vector2(56, 0); }
        if (sk.Kind is not ("heal" or "buff" or "enchant" or "ward" or "resurrect")) Stat("Damage", $"{c.Dmg:0}" + (sk.Kind == "zone" ? "/tick" : c.Count > 1 ? $" x{c.Count}" : ""));
        if (sk.Kind is not ("heal" or "buff" or "enchant" or "ward" or "resurrect") && c.Dmg > 0) Stat("Your hit", $"~{DamageMath.SkillHit(c):0} {sk.Type}");
        if (sk.Kind is not ("heal" or "buff" or "enchant" or "ward" or "resurrect") && DamageMath.SkillScaling(sk, d) is { Length: > 0 } scl) Stat("Scales with", scl);
        if (sk.Kind == "heal") Stat("Heals", $"{c.Heal * 100:0}% hp");
        if (c.Mp > 0) Stat("Mana", $"{c.Mp:0}"); if (c.St > 0) Stat("Stamina", $"{c.St:0}");
        // a held (channelled) cast pays the same mana to start, then drains while held (PlayerChannel.ChannelProgress)
        if (c.Mp > 0 && SpellChannel.Can(sk) && SpellChannel.Drain > 0) Stat("Held", $"{c.Mp:0} to start, then {SpellChannel.Drain * c.Mp:0} mana/s");
        Stat("Cooldown", $"{c.Cd:0.0} s"); Stat("Use time", $"{c.Cast:0.00} s");
        if (c.Radius > 0) Stat("Area", $"{c.Radius:0.0} m");
        if (sk.Kind == "projectile") Stat("Speed", $"{c.Speed:0} m/s");
        if (c.Pierce > 0) Stat("Pierce", c.Pierce.ToString()); if (c.Chain > 0) Stat("Chains", c.Chain.ToString());
        if (c.Homing) Stat("Homing", "yes"); if (c.Stun > 0) Stat("Stun", $"{c.Stun:0.0} s"); if (c.Up > 0) Stat("Knock-up", $"{c.Up:0}");
        if (c.Echo > 0) Stat("Echo", c.Echo > 1 ? $"repeats x{Mathf.Min(c.Echo, 3)}" : "repeats"); if (c.Leech > 0) Stat("Leech", $"{c.Leech:0}%");
        if (c.CritC > 0) Stat("Crit chance", $"+{c.CritC:0}%"); if (c.Execute > 0) Stat("Execute", $"+{c.Execute:0}%");
        if (c.SelfHeal > 0) Stat("Heals on use", $"{c.SelfHeal:0.#}% hp"); if (c.ManaBack > 0) Stat("Cost refund", $"{c.ManaBack:0}%");
        if (c.Dur > 0 && sk.Kind is not ("projectile" or "chain" or "nova" or "strike" or "melee" or "spin" or "leap" or "dash" or "rush" or "hook" or "blinkto" or "resurrect")) Stat("Duration", $"{c.Dur:0.#} s");
        if (sk.Kind == "enchant") Row(v, "Party aura: every ally in the area gets it" + (sk.X.ContainsKey("ward") ? $"; shield {sk.X["ward"] * 100:0}% hp" : "") + (sk.X.ContainsKey("hot") ? $"; heals {sk.X["hot"]:0.#}% hp/s" : "") + (sk.X.ContainsKey("cleanse") ? "; cleanses" : ""), new Color(1f, .9f, .6f), 13);
        if (sk.Buff.Count > 0) Row(v, string.Join(", ", sk.Buff.Select(kv => TreeDb.StatText(kv.Key, kv.Value))), new Color(.75f, .92f, 1f), 13);
        if (c.Auto != "") Stat("Auto-cast", c.Auto == "timer" ? $"every {c.AutoCd:0} s" : c.Auto == "hit" ? "when hit" : "on crit");
        if (c.Status.Count > 0) Row(v, "Effects: " + string.Join(", ", c.Status.Select(s => $"{Dmg.Status(s.id)?.Name ?? s.id} {s.chance * 100:0}%")), new Color(.8f, .9f, 1f), 13);

        // rune slots (Skill Runes, SkillRunes.cs): they open at the ranks in data/skills.json sockets.atRank; a rune taken out goes back to the pack
        var sh = new HBoxContainer(); v.AddChild(sh);
        var mt = Header("Rune slots", sh).GetParent<Control>(); mt.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        if (!learned) { Row(v, $"Learn the skill to place Skill Runes in it ({string.Join(", ", Enumerable.Range(0, Skills.MaxSockets).Select(i => $"slot {i + 1} at rank {Skills.SocketRank(i)}"))}).", Dim, 14); return; }
        int open = Skills.Sockets(ss!.Rank); while (ss.Sup.Count < open) ss.Sup.Add("");
        Lbl($"{ss.Sup.Take(open).Count(s => s != "")}/{open} used", 14, Dim, sh);
        var sockets = new HBoxContainer(); sockets.AddThemeConstantOverride("separation", 8); v.AddChild(sockets);
        for (int i = 0; i < Skills.MaxSockets; i++)
        {
            int sock = i; bool locked = i >= open; var sp = !locked && i < ss.Sup.Count ? Skills.Sup(ss.Sup[i]) : null;
            var ru = sp != null ? SkillRunes.Get(SkillRunes.IdFor(sp.Id)) : null; var col = ru?.Col ?? UiTheme.Accent;
            var slot = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; slot.AddThemeConstantOverride("separation", 4); sockets.AddChild(slot);
            void Click(bool right)
            {
                if (locked) return;
                if (right && sp != null) { _openSocket = -1; Do(Skills.Socket(sk.Id, sock, ""), ""); return; }   // right-click: take it out, back to the pack
                _openSocket = _openSocket == sock ? -1 : sock; OpenSkills();
            }
            var cell = new RuneSlot { IconId = ru?.Name ?? "", Tint = col, CustomMinimumSize = new Vector2(40, 40), Selected = _openSocket == i };
            cell.TooltipText = locked ? $"Opens at rank {Skills.SocketRank(i)}" : sp != null ? $"{ru?.Name ?? sp.Name}\n{sp.Desc}\nClick: change it   Right-click: take it out (back to your pack)" : "Empty rune slot\nClick, then pick a rune; or drag a rune onto it";
            if (!locked) cell.DropRune = rid =>
            {
                var r = SkillRunes.Get(rid); if (r == null || r.Attack) { Note("Only Skill Runes fit a skill's rune slots (Attack Runes go in Basic attacks)", new Color(1, .6f, .5f)); return; }
                _openSocket = -1; Do(Skills.Socket(sk.Id, sock, r.Mod), "");
            };
            cell.Clicked += Click; slot.AddChild(cell);
            string label = locked ? $"Opens at rank {Skills.SocketRank(i)}" : sp != null ? sp.Name : "+  Empty slot";
            var b = Btn(label, () => Click(false), true);
            b.CustomMinimumSize = new Vector2(0, 40); b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; b.Disabled = locked; b.ClipText = true;
            b.AddThemeStyleboxOverride("normal", UiTheme.Box(sp != null ? col with { A = .14f } : UiTheme.Button, _openSocket == i ? UiTheme.Highlight : sp != null ? col : UiTheme.AccentSoft, _openSocket == i ? 2 : 1, 10, 4, 0));
            if (sp != null) b.AddThemeColorOverride("font_color", col.Lightened(.35f));
            if (sp != null) { var spc = sp; b.MouseEntered += () => Info(GetViewport().GetMousePosition(), ru?.Name ?? spc.Name, col.Lightened(.3f), new[] { (spc.Desc, Colors.White, 14), ("Click to change; right-click the stone to take it out", UiTheme.Dim, 12) }); b.MouseExited += HideInfo; }
            slot.AddChild(b);
        }
        if (_openSocket >= 0 && _openSocket < open)
        {
            // the picker: the Skill Runes in the pack, by family (click one, or drag it onto a slot)
            int sock = _openSocket;
            var pickScroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 200), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; v.AddChild(pickScroll);
            var pick = new HFlowContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; pick.AddThemeConstantOverride("h_separation", 6); pick.AddThemeConstantOverride("v_separation", 6); pickScroll.AddChild(pick);
            int shown = 0;
            foreach (var ru in SkillRunes.All)
            {
                if (ru.Attack || Skills.Sup(ru.Mod) is not { } sp || !Skills.Fits(sp, sk)) continue;
                if (SkillRunes.Have(ru.Id) <= 0 && !d.Supports.Contains(sp.Id)) continue;
                bool here = ss.Sup[sock] == sp.Id, elsewhere = !here && ss.Sup.Contains(sp.Id); string sid = sp.Id;
                var rc = RuneCell(ru.Id, 50); if (elsewhere || here) rc.Modulate = new Color(1, 1, 1, .4f);
                string on = Skills.OnSkill(sp, sk);
                rc.TooltipText += (on != "" ? $"\nOn {sk.Name}: {on}." : "") + (elsewhere ? "\nAlready in another slot of this skill" : here ? "\nIn this slot" : "\nClick to place it in this slot");
                rc.Clicked += _ => { if (elsewhere || here) return; _openSocket = -1; Do(Skills.Socket(sk.Id, sock, sid), ""); };
                pick.AddChild(rc); shown++;
            }
            if (ss.Sup[sock] != "") pick.AddChild(Btn("Take the rune out", () => { _openSocket = -1; Do(Skills.Socket(sk.Id, sock, ""), ""); }, true));
            if (shown == 0) Row(v, $"You carry no Skill Runes. Carve them at a Rune Table (Skill runes, {Inputs.KeyOf(Inputs.ModsUi)}, shows what each costs).", Dim, 13);
        }
        else
        {
            foreach (var sid in ss.Sup.Take(open)) if (Skills.Sup(sid) is { } sp) { string on = Skills.OnSkill(sp, sk); Row(v, $"{SkillRunes.NameOf(SkillRunes.IdFor(sp.Id))}:  {sp.Desc}" + (on != "" ? $"  On {sk.Name}: {on}." : ""), UiTheme.Text, 13); }
            int carry = SkillRunes.All.Where(r => !r.Attack).Sum(r => SkillRunes.Have(r.Id));
            Row(v, $"You carry {carry} Skill Rune{(carry == 1 ? "" : "s")}. Click a slot to place one (or drag it on). Right-click a rune stone to take it out: it goes back to your pack.", Dim, 13);
        }
    }

    void Do(string? err, string ok)
    {
        if (err != null) { Note(err, new Color(1, .6f, .5f)); return; }
        if (ok != "") { Note(ok, Gold); Sfx.Play("level"); } else Sfx.Play("click");
        Game.Notify(); OpenSkills();
    }
}

/// <summary>Draws one vector icon inside a framed box.</summary>
public partial class IconBox : Control
{
    public string Icon = "";
    public override void _Draw()
    {
        var r = new Rect2(Vector2.Zero, Size); DrawRect(r, new Color(.02f, .05f, .1f, .8f)); DrawRect(r, UiTheme.Accent with { A = .6f }, false, 1.5f);
        Icons.Draw(this, Icon, r.GetCenter(), Size.Y * .7f);
    }
}
