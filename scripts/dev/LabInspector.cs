using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;

namespace TwinRealms;

/// <summary>One value the inspector edits: a data-file entry (written through the dev menu edits) or, with File null, a live-only value.</summary>
public sealed class LabKnob
{
    public enum K { Num, Color, Choice, Bool }
    public string Label = "", Path = "", Help = ""; public string? File;
    public K Kind = K.Num;
    public double Base = 1, Lo = 0, Hi = 2; public string BaseText = "ffffff"; public bool BaseBool; public string[] Choices = Array.Empty<string>();
    /// <summary>Applies the change live: (value in force before, value in force now).</summary>
    public Action<object, object>? Live;
    /// <summary>World Lab part rebuilt after the edit ("" = none).</summary>
    public string Part = "";
    public bool Wheel;
    object? _liveVal;
    public object BaseValue => Kind switch { K.Num => Base, K.Bool => BaseBool, _ => BaseText };
    public object? Edit => File == null ? _liveVal : DevTunables.Edit(File, Path);
    public object Value => Edit ?? BaseValue;
    public void SetLive(object? v) => _liveVal = v;
    public string Key => (File ?? "live") + ":" + Path;
    public double Num => Value is double d ? d : Value is bool b ? (b ? 1 : 0) : double.TryParse(Value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : Base;
    public string Text => Value is string s ? s : Value.ToString() ?? "";
}

/// <summary>
/// The pick &amp; edit inspector (docked left): what was picked, which data entry draws it, and its knobs. Every edit applies live to the
/// picked thing and to everything drawn from the same entry (every sword of that model, every villager of that role, every rock of that
/// model), and is written as a dev menu edit (DevTunables.Set: user://dev_tuning.json, shown in /dev, written by /dev export). Undo keeps
/// the last 40 edits; "reset this" clears every edit of the panel. Data keys added for this (defaults keep the old look): env.json
/// modelScale.&lt;model&gt;, weapons.json kaykit.fit.&lt;kit model&gt;.{scale,x,y,z,rx,ry,rz}, avatar.json kaykit.chibi.{arms,hands,feet},
/// avatar.json kaykit.npcTint.&lt;npc id or role&gt;, gather.json nodes.&lt;id&gt;.scale; enemies.json size now also sizes character-model foes.
/// </summary>
public partial class LabInspector : PanelContainer
{
    LabTarget? _t;
    VBoxContainer _box = null!; Label _title = null!, _src = null!, _status = null!;
    readonly List<LabKnob> _knobs = new();
    readonly List<(LabKnob k, Action sync)> _rows = new();
    readonly List<(LabKnob k, object? prev, ulong at)> _undo = new();
    float _saveT = -1; bool _sync;
    static readonly Dictionary<string, JsonNode?> _baseDocs = new();

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop; Visible = false;
        AddThemeStyleboxOverride("panel", UiTheme.Box(UiTheme.Panel, UiTheme.AccentSoft, 1, UiTheme.PadX, UiTheme.PadY, UiTheme.GlowSize));
        SetAnchorsPreset(LayoutPreset.TopLeft); Position = new Vector2(10, 40);
        var outer = new VBoxContainer(); outer.AddThemeConstantOverride("separation", 4); AddChild(outer);
        _title = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(390, 0) }; _title.AddThemeFontSizeOverride("font_size", 17); _title.AddThemeColorOverride("font_color", new Color(1f, .9f, .55f));
        _src = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(390, 0) }; _src.AddThemeFontSizeOverride("font_size", 12); _src.AddThemeColorOverride("font_color", new Color(.75f, .8f, .85f));
        outer.AddChild(_title); outer.AddChild(_src);
        var bar = new HBoxContainer(); outer.AddChild(bar);
        Button B(string txt, Action a) { var b = new Button { Text = txt, FocusMode = FocusModeEnum.None }; b.Pressed += a; bar.AddChild(b); return b; }
        B("Undo", () => Say(Undo())); B("Reset this", () => Say(ResetThis())); B("Deselect", () => LabPick.I?.Deselect());
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(390, 0) }; _status.AddThemeFontSizeOverride("font_size", 12); _status.AddThemeColorOverride("font_color", new Color(.6f, 1f, .7f));
        outer.AddChild(_status);
        var sc = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(400, 200), SizeFlagsVertical = SizeFlags.ExpandFill };
        outer.AddChild(sc);
        _box = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill }; _box.AddThemeConstantOverride("separation", 3); sc.AddChild(_box);
    }

    void Say(string s) { if (_status != null) _status.Text = s; }

    public void Tick(float dt)
    {
        if (_saveT > 0 && (_saveT -= dt) <= 0) DevTunables.Save();
        if (_partT > 0 && (_partT -= dt) <= 0) { foreach (var p in _parts) LabHook.Request(p); _parts.Clear(); }
        var vs = GetViewportRect().Size;
        if (GetChild(0) is VBoxContainer v && v.GetChildCount() > 4 && v.GetChild(4) is ScrollContainer sc) sc.CustomMinimumSize = new Vector2(400, Mathf.Max(160, vs.Y - 200));
    }
    /// <summary>Writes pending edits now (closing, leaving).</summary>
    public void Flush()
    {
        if (_saveT > 0 || DevTunables.Dirty) { _saveT = -1; DevTunables.Save(); }
        if (_parts.Count > 0) { foreach (var p in _parts) LabHook.Request(p); _parts.Clear(); _partT = -1; }
    }
    readonly HashSet<string> _parts = new(); float _partT = -1;

    // ---------------------------------------------------------------- show a target
    public void Show(LabTarget? t)
    {
        if (t != null && _t != null && t.Id == _t.Id && Visible) return;
        _t = t; _knobs.Clear(); _rows.Clear();
        foreach (var c in _box.GetChildren()) { _box.RemoveChild(c); c.QueueFree(); }
        Visible = t != null; if (t == null) return;
        _title.Text = t.Title + (t.BodyPart != "" ? "   [" + t.BodyPart + "]" : "");
        _src.Text = "data: " + t.Source + (LabHook.Active ? "" : "   (no World Lab: parts that need a rebuild show on the next start)");
        _status.Text = "";
        try { Build(t); }
        catch (Exception e) { Section("could not read the data: " + e.Message); GD.PushError("[LAB] inspector: " + e); }
        if (_knobs.Count == 0) Section("nothing to tune here");
    }

    void Build(LabTarget t)
    {
        switch (t.Kind)
        {
            case "hero": HeroKnobs(t); BodyKnobs(t); break;
            case "npc": NpcKnobs(t); BodyKnobs(t); break;
            case "avatar": AvatarModelKnobs(t); BodyKnobs(t); break;
            case "monster": MonsterKnobs(t); if (t.Av != null) BodyKnobs(t); break;
            case "creature": Entry("creatures.json", "creatures." + t.Key, "monsters", () => LabLive.RemakeCreatures(t.Key)); break;
            case "weapon": WeaponKnobs(t); break;
            case "shield": ShieldKnobs(); break;
            case "prop": PropKnobs(t); break;
            case "block":
                Section("Block " + t.Key + " (rebuilt by the World Lab)");
                Add(new LabKnob { Label = "tint", File = "blocks.json", Path = "kaykit.blocks." + t.Key + ".tint", Kind = LabKnob.K.Color, BaseText = BaseStr("blocks.json", "kaykit.blocks." + t.Key + ".tint", "ffffff"), Part = "blocks" });
                Entry("blocks.json", "blocks." + t.Key, "blocks", null);
                Entry("blocks.json", "kaykit.blocks." + t.Key, "blocks", null, "KayKit look");
                break;
            case "gather": GatherKnobs(t); break;
            case "break": BreakKnobs(t); break;
            case "terrain": Entry("look.json", "terrain", "terrain", null, "Ground look"); break;
            default: NodeKnobs(t); break;
        }
    }

    // ---------------------------------------------------------------- per kind
    void HeroKnobs(LabTarget t)
    {
        string cls = t.Av?.Look.Class ?? "";
        if (cls != "")
            Add(new LabKnob { Label = "model (" + cls + ")", File = "avatar.json", Path = "kaykit.byClass." + cls, Kind = LabKnob.K.Choice, Choices = KayModels(), BaseText = BaseStr("avatar.json", "kaykit.byClass." + cls, BaseStr("avatar.json", "kaykit.byClass.default", "knight")), Live = (_, _) => LabLive.RebuildHero(), Help = "KayKit model for this class" });
    }
    void NpcKnobs(LabTarget t)
    {
        if (t.Node is not Npc np) return;
        string role = np.Outfit != "" && Avatar.Npc(np.Outfit) != null ? np.Outfit : np.NpcName.StartsWith("Guard") ? "guard" : np.Role;
        Section("Villager " + np.Id + "  (role " + role + ")");
        var models = KayModels();
        Add(new LabKnob { Label = "model: this NPC", File = "avatar.json", Path = "kaykit.npcs." + np.Id, Kind = LabKnob.K.Choice, Choices = models, BaseText = BaseStr("avatar.json", "kaykit.npcs." + np.Id, BaseStr("avatar.json", "kaykit.npcs." + role, models.FirstOrDefault() ?? "")), Live = (_, _) => LabLive.RebuildNpcs(np.Id) });
        Add(new LabKnob { Label = "model: every " + role, File = "avatar.json", Path = "kaykit.npcs." + role, Kind = LabKnob.K.Choice, Choices = models, BaseText = BaseStr("avatar.json", "kaykit.npcs." + role, models.FirstOrDefault() ?? ""), Live = (_, _) => LabLive.RebuildNpcs(role) });
        Add(new LabKnob { Label = "tint: this NPC", File = "avatar.json", Path = "kaykit.npcTint." + np.Id, Kind = LabKnob.K.Color, BaseText = "ffffff", Live = (_, _) => LabLive.RebuildNpcs(np.Id) });
        Add(new LabKnob { Label = "tint: every " + role, File = "avatar.json", Path = "kaykit.npcTint." + role, Kind = LabKnob.K.Color, BaseText = "ffffff", Live = (_, _) => LabLive.RebuildNpcs(role) });
    }
    void AvatarModelKnobs(LabTarget t)
    {
        // gallery characters: "class:<id>", "role:<role>" or a model key
        if (t.Key.StartsWith("class:")) { string c = t.Key[6..]; Add(new LabKnob { Label = "model (" + c + ")", File = "avatar.json", Path = "kaykit.byClass." + c, Kind = LabKnob.K.Choice, Choices = KayModels(), BaseText = BaseStr("avatar.json", "kaykit.byClass." + c, "knight"), Live = (_, _) => { LabLive.RebuildHero(); AssetGallery.RebuildCharacters(); } }); }
        else if (t.Key.StartsWith("role:")) { string r = t.Key[5..]; Add(new LabKnob { Label = "model (" + r + ")", File = "avatar.json", Path = "kaykit.npcs." + r, Kind = LabKnob.K.Choice, Choices = KayModels(), BaseText = BaseStr("avatar.json", "kaykit.npcs." + r, "rogue"), Live = (_, _) => { LabLive.RebuildNpcs(r); AssetGallery.RebuildCharacters(); } }); Add(new LabKnob { Label = "tint (" + r + ")", File = "avatar.json", Path = "kaykit.npcTint." + r, Kind = LabKnob.K.Color, BaseText = "ffffff", Live = (_, _) => { LabLive.RebuildNpcs(r); AssetGallery.RebuildCharacters(); } }); }
    }
    void BodyKnobs(LabTarget t)
    {
        if (t.Av == null || !t.Av.IsKay) { if (t.Av != null) Section("Body: not a KayKit body (no chibi proportions)"); return; }
        Section("Body proportions (every KayKit body: hero, villagers, foes)" + (t.BodyPart != "" ? "  clicked: " + t.BodyPart : ""));
        var parts = new[] { "head", "torso", "shoulders", "arms", "hands", "legs", "feet" };
        var order = t.BodyPart != "" ? parts.OrderBy(p => p == t.BodyPart ? 0 : 1).ToArray() : parts;
        foreach (var p in order)
        {
            double lo = p is "torso" or "legs" or "shoulders" ? .5 : .4, hi = p is "hands" or "feet" ? 2.5 : p is "torso" or "legs" ? 1.5 : p == "shoulders" ? 4 : 2;
            Add(new LabKnob { Label = p + (p == t.BodyPart ? "  *" : ""), File = "avatar.json", Path = "kaykit.chibi." + p, Base = BaseNum("avatar.json", "kaykit.chibi." + p, 1), Lo = lo, Hi = hi, Wheel = p == t.BodyPart || (t.BodyPart == "" && p == "head"), Live = (_, _) => LabLive.Reshape() });
        }
        Add(new LabKnob { Label = "height (m)", File = "avatar.json", Path = "kaykit.height", Base = BaseNum("avatar.json", "kaykit.height", 1.7), Lo = 1, Hi = 2.6, Live = (_, _) => LabLive.Reshape() });
        Add(new LabKnob { Label = "held item size", File = "avatar.json", Path = "kaykit.weaponScale", Base = BaseNum("avatar.json", "kaykit.weaponScale", 1), Lo = .3, Hi = 2.5, Live = (_, _) => LabLive.Reshape() });
    }
    void MonsterKnobs(LabTarget t)
    {
        string p = "enemies." + t.Key;
        double size = BaseNum("enemies.json", p + ".size", 0); if (size <= 0) size = 1;
        Section("Monster " + t.Key);
        Add(new LabKnob { Label = "size", File = "enemies.json", Path = p + ".size", Base = size, Lo = .1, Hi = Math.Max(3, size * 3), Wheel = true, Live = (_, _) => LabLive.RemakeMonsters(t.Key), Help = "drawn size (1 = as made)" });
        Add(new LabKnob { Label = "tint", File = "enemies.json", Path = p + ".tint", Kind = LabKnob.K.Color, BaseText = BaseStr("enemies.json", p + ".tint", "ffffff"), Live = (_, _) => LabLive.RemakeMonsters(t.Key), Help = "colour multiplied over the model" });
        Entry("enemies.json", p, "monsters", () => LabLive.RemakeMonsters(t.Key));
        var proc = BaseStr("enemies.json", p + ".proc", "");
        if (proc != "") Entry("creatures.json", "creatures." + proc, "monsters", () => LabLive.RemakeCreatures(proc), "Animal body (creatures.json " + proc + ")");
    }
    void WeaponKnobs(LabTarget t)
    {
        string kit = t.Key, f = "kaykit.fit." + kit;
        Section("Held weapon " + kit + " -> " + KayKitWeapons.For(kit) + "  (every item drawn with it)");
        void Fit(string k, string label, double b, double lo, double hi, bool wheel = false) =>
            Add(new LabKnob { Label = label, File = "weapons.json", Path = f + "." + k, Base = BaseNum("weapons.json", f + "." + k, b), Lo = lo, Hi = hi, Wheel = wheel, Live = (_, _) => LabLive.Refit(kit) });
        Fit("scale", "size", 1, .2, 3, true);
        Fit("x", "grip offset x (m)", 0, -.4, .4); Fit("y", "grip offset y (m, along the blade)", 0, -.6, .6); Fit("z", "grip offset z (m)", 0, -.4, .4);
        Fit("rx", "turn x (deg)", 0, -180, 180); Fit("ry", "turn y (deg)", 0, -180, 180); Fit("rz", "turn z (deg)", 0, -180, 180);
        string kk = KayKitWeapons.For(kit);
        if (kk != "") Entry("weapons.json", "kaykit.models." + kk, "weapons", () => LabLive.RefitAll(), "KayKit model " + kk + " (guard, rot)");
        HandKnobs("right");
    }
    void HandKnobs(string hand)
    {
        Section("Grip of every KayKit hand (" + hand + ")");
        for (int i = 0; i < 3; i++)
        {
            int ax = i;
            Add(new LabKnob { Label = "hand nudge " + "xyz"[i] + " (m)", File = "avatar.json", Path = "kaykit.holdNudge." + hand + "." + i, Base = BaseNum("avatar.json", "kaykit.holdNudge." + hand + "." + i, 0), Lo = -.25, Hi = .25,
                Live = (o, n) => LabLive.Nudge(hand, ax, (float)(D(n) - D(o))) });
        }
    }
    void ShieldKnobs()
    {
        Section("Shield (every shield)");
        Add(new LabKnob { Label = "size", File = "avatar.json", Path = "shieldSize", Base = BaseNum("avatar.json", "shieldSize", .62), Lo = .2, Hi = 1.6, Wheel = true, Live = (o, n) => LabLive.ShieldSize(D(o) > 0 ? (float)(D(n) / D(o)) : 1f) });
        HandKnobs("shield");
    }
    void PropKnobs(LabTarget t)
    {
        string name = t.Key;
        Section("Model " + name + "  (every placement of it, everywhere)");
        Add(new LabKnob { Label = "size", File = "env.json", Path = "modelScale." + name, Base = BaseNum("env.json", "modelScale." + name, 1), Lo = .1, Hi = 4, Wheel = true,
            Live = (o, n) => { if (D(o) > 0) LabLive.PropScale(name, (float)(D(n) / D(o))); }, Help = "env.json modelScale" });
        string folder = name.Contains('/') ? name[..name.IndexOf('/')] : "";
        if (folder != "" && BaseDoc("env.json") is JsonObject env && env["folderScale"] is JsonObject fs && fs[folder] != null)
            Add(new LabKnob { Label = "whole folder " + folder + " (rebuild)", File = "env.json", Path = "folderScale." + folder, Base = BaseNum("env.json", "folderScale." + folder, 1), Lo = .1, Hi = 4, Part = "props" });
        var uses = Uses(name);
        if (uses.Count > 0) Section("used in env.json: " + string.Join(", ", uses.Take(6)) + (uses.Count > 6 ? " ..." : ""));
        Section("(trees, rocks, bushes and flowers: the World Lab \"vegetation\" rebuild re-spreads them; houses merged from pieces change on rebuild)");
    }
    void GatherKnobs(LabTarget t)
    {
        string p = "nodes." + t.Key;
        Section("Gather node " + t.Key);
        Add(new LabKnob { Label = "size", File = "gather.json", Path = p + ".scale", Base = BaseNum("gather.json", p + ".scale", 1), Lo = .2, Hi = 3, Wheel = true, Live = (_, n) => LabLive.GatherScale(t.Key, (float)D(n)) });
        Entry("gather.json", p, "", null);
    }
    void BreakKnobs(LabTarget t)
    {
        string p = "types." + t.Key;
        Section("Breakable " + t.Key);
        Add(new LabKnob { Label = "height (m)", File = "breakables.json", Path = p + ".height", Base = BaseNum("breakables.json", p + ".height", .9), Lo = .1, Hi = 4, Wheel = true, Live = (o, n) => LabLive.BreakHeight(t.Key, (float)D(o), (float)D(n)) });
        Entry("breakables.json", p, "", null);
    }
    void NodeKnobs(LabTarget t)
    {
        if (t.Node is CollisionObject3D || (t.Node == null && t.Mmi == null)) { Section("A physics body with no data entry behind it: nothing to tune here"); return; }
        Section("No data entry draws this: changes are live only (lost on rebuild)");
        var tgt = t;
        Add(new LabKnob { Label = "size (live only)", File = null, Path = "scale", Base = 1, Lo = .1, Hi = 4, Wheel = true, Live = (o, n) => LabLive.NodeScale(tgt, D(o) > 0 ? (float)(D(n) / D(o)) : 1f) });
    }

    static double D(object o) => o is double d ? d : o is float f ? f : 0;

    // ---------------------------------------------------------------- generic data entry rows
    /// <summary>Every number, switch and colour of a data entry (two levels deep, up to 40 rows).</summary>
    void Entry(string file, string path, string part, Action? live, string title = "")
    {
        var node = DevTunables.GetPath(BaseDoc(file), path);
        if (node == null) return;
        Section((title != "" ? title : "Data") + ": " + file + " " + path);
        int n = 0;
        void Walk(JsonNode x, string p, string label, int depth)
        {
            if (n >= 40) return;
            switch (x)
            {
                case JsonObject o:
                    if (depth > 2) return;
                    foreach (var (k, v) in o) if (v != null && !k.StartsWith("_") && !k.Contains('.')) Walk(v, p + "." + k, label == "" ? k : label + "." + k, depth + 1);
                    break;
                case JsonArray a:
                    if (a.Count > 4 || a.Any(e => e is not JsonValue ev || ev.GetValueKind() != JsonValueKind.Number)) return;
                    for (int i = 0; i < a.Count; i++) Walk(a[i]!, p + "." + i, label + "[" + i + "]", depth + 1);
                    break;
                case JsonValue v:
                {
                    var kind = v.GetValueKind(); var k = new LabKnob { Label = label == "" ? path : label, File = file, Path = p, Part = part, Live = live == null ? null : (_, _) => live() };
                    if (kind == JsonValueKind.Number && v.TryGetValue<double>(out var d))
                    {
                        k.Base = d; var (lo, hi) = d == 0 ? (0.0, 1.0) : d > 0 ? (0.0, d * 2) : (d * 2, -d * 2);
                        if (label.EndsWith("tint") || label.Contains("scale") || label == "size") hi = Math.Max(hi, 3);
                        k.Lo = lo; k.Hi = hi;
                    }
                    else if (kind is JsonValueKind.True or JsonValueKind.False) { k.Kind = LabKnob.K.Bool; k.BaseBool = kind == JsonValueKind.True; }
                    else if (kind == JsonValueKind.String && v.TryGetValue<string>(out var s) && DevTunables.IsHex(s)) { k.Kind = LabKnob.K.Color; k.BaseText = s; }
                    else return;
                    if (_knobs.Any(e => e.Key == k.Key)) return;   // already a special knob
                    Add(k); n++;
                    break;
                }
            }
        }
        Walk(node, path, "", 0);
    }

    // ---------------------------------------------------------------- rows
    void Section(string text)
    {
        var l = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(380, 0) };
        l.AddThemeFontSizeOverride("font_size", 13); l.AddThemeColorOverride("font_color", new Color(.55f, .85f, 1f));
        _box.AddChild(new HSeparator()); _box.AddChild(l);
    }

    void Add(LabKnob k)
    {
        _knobs.Add(k);
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 4); _box.AddChild(row);
        var name = new Label { Text = k.Label, CustomMinimumSize = new Vector2(150, 0), ClipText = true, TooltipText = (k.Help != "" ? k.Help + "\n" : "") + (k.File ?? "live") + " " + k.Path, MouseFilter = MouseFilterEnum.Pass };
        name.AddThemeFontSizeOverride("font_size", 12); row.AddChild(name);
        var reset = new Button { Text = "x", TooltipText = "back to the data file's value", FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(22, 0) };
        reset.Pressed += () => Set(k, null, true);
        Action sync;
        switch (k.Kind)
        {
            case LabKnob.K.Num:
            {
                var sl = new HSlider { MinValue = Math.Min(k.Lo, k.Num), MaxValue = Math.Max(k.Hi, k.Num), Step = 0, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(120, 0), FocusMode = FocusModeEnum.None };
                var box = new LineEdit { CustomMinimumSize = new Vector2(64, 0), SelectAllOnFocus = true };
                box.AddThemeFontSizeOverride("font_size", 12);
                sl.ValueChanged += v => { if (!_sync) Set(k, Math.Round(v, 4), true, true); };
                box.TextSubmitted += s => { if (double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) Set(k, d, true); box.ReleaseFocus(); };
                row.AddChild(sl); row.AddChild(box);
                sync = () => { _sync = true; double v = k.Num; if (v < sl.MinValue) sl.MinValue = v; if (v > sl.MaxValue) sl.MaxValue = v; sl.Value = v; if (!box.HasFocus()) box.Text = v.ToString("0.###", CultureInfo.InvariantCulture); _sync = false; };
                break;
            }
            case LabKnob.K.Color:
            {
                var cp = new ColorPickerButton { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(120, 22), EditAlpha = false, FocusMode = FocusModeEnum.None };
                cp.ColorChanged += c => { if (!_sync) Set(k, c.ToHtml(false), true, true); };
                row.AddChild(cp);
                sync = () => { _sync = true; try { cp.Color = Color.FromHtml(k.Text); } catch { } _sync = false; };
                break;
            }
            case LabKnob.K.Choice:
            {
                var ob = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill, FocusMode = FocusModeEnum.None };
                foreach (var c in k.Choices) ob.AddItem(c);
                ob.ItemSelected += i => { if (!_sync && i >= 0 && i < k.Choices.Length) Set(k, k.Choices[i], true); };
                row.AddChild(ob);
                sync = () => { _sync = true; int i = Array.IndexOf(k.Choices, k.Text); if (i < 0 && k.Text != "") { ob.AddItem(k.Text); i = ob.ItemCount - 1; } ob.Selected = i; _sync = false; };
                break;
            }
            default:
            {
                var cb = new CheckBox { SizeFlagsHorizontal = SizeFlags.ExpandFill, FocusMode = FocusModeEnum.None };
                cb.Toggled += on => { if (!_sync) Set(k, on, true); };
                row.AddChild(cb);
                sync = () => { _sync = true; cb.ButtonPressed = k.Value is bool b && b; _sync = false; };
                break;
            }
        }
        row.AddChild(reset);
        Action full = () => { sync(); name.AddThemeColorOverride("font_color", k.Edit != null ? new Color(1f, .85f, .4f) : new Color(.9f, .9f, .9f)); };
        full();
        _rows.Add((k, full));
    }
    void SyncRows() { foreach (var (_, s) in _rows) s(); }

    // ---------------------------------------------------------------- edits, undo
    /// <summary>Sets a knob (null = back to the data file's value), applies it live, records it for undo (drags and wheel ticks merge).</summary>
    void Set(LabKnob k, object? v, bool record, bool merge = false)
    {
        object old = k.Value; object? prevEdit = k.Edit;
        if (v is string s && k.Kind == LabKnob.K.Color) v = s.TrimStart('#').ToLowerInvariant();
        if (v != null && Same(v, k.BaseValue)) v = null;
        if (record)
        {
            ulong now = Time.GetTicksMsec();
            if (!(merge && _undo.Count > 0 && _undo[^1].k == k && now - _undo[^1].at < 900)) { _undo.Add((k, prevEdit, now)); if (_undo.Count > 40) _undo.RemoveAt(0); }
            else _undo[^1] = (k, _undo[^1].prev, now);
        }
        if (k.File != null)
        {
            DevTunables.Set(k.File, k.Path, v); _saveT = .6f;
            ReloadData(k.File);
        }
        else k.SetLive(v);
        object cur = k.Value;
        try { k.Live?.Invoke(old, cur); } catch (Exception e) { GD.PushError("[LAB] live " + k.Path + ": " + e); }
        if (k.Part != "") { _parts.Add(k.Part); _partT = .45f; }   // World Lab rebuilds wait for the slider to rest
        Say($"{(k.File ?? "live")} {k.Path} = {DevTunables.Show(cur)}" + (k.Part != "" && !LabHook.Active && k.Live == null ? "  (shows after a restart: no World Lab)" : ""));
        SyncRows();
    }
    static bool Same(object a, object b) => a switch
    {
        double x when b is double y => Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Abs(y)),
        bool x when b is bool y => x == y,
        string x when b is string y => string.Equals(x.TrimStart('#'), y.TrimStart('#'), StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    public string Undo()
    {
        if (_undo.Count == 0) return "nothing to undo";
        var (k, prev, _) = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        Set(k, prev, false);
        return "undone: " + k.Label + " = " + DevTunables.Show(k.Value);
    }
    string ResetThis()
    {
        int n = 0;
        foreach (var k in _knobs.ToList()) if (k.Edit != null) { Set(k, null, true); n++; }
        return n == 0 ? "no edits here" : n + " value(s) back to the data files";
    }
    /// <summary>Mouse wheel over the selection: its size knob times step.</summary>
    public string Wheel(float step)
    {
        var k = _knobs.FirstOrDefault(x => x.Wheel && x.Kind == LabKnob.K.Num);
        if (k == null) return "this has no size to change";
        Set(k, Math.Round(k.Num * step, 4), true, true);
        return k.Label + " " + k.Num.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>Makes the systems that cache a data file read it again (edits are laid over it by JsonUtil.Load).</summary>
    static void ReloadData(string file)
    {
        switch (file)
        {
            case "weapons.json": KayKitWeapons.Reload(); break;
            case "avatar.json": Avatar.ResetCfg(); break;
            case "env.json": Kit.ResetCfg(); break;
            case "enemies.json": EnemyDb.Reset(); break;
            case "creatures.json": CreatureModel.Reset(); break;
            case "look.json": KayKitLook.Reset(); break;
        }
        try { DevTunables.Reload(file); } catch (Exception e) { GD.PushError("[LAB] reload " + file + ": " + e.Message); }
    }

    // ---------------------------------------------------------------- data helpers
    /// <summary>A data file as the game reads it without the dev menu edits (with data/tuning.json), parsed once.</summary>
    static JsonNode? BaseDoc(string file)
    {
        if (_baseDocs.TryGetValue(file, out var n)) return n;
        try { using var doc = JsonUtil.Load("res://data/" + file, false); n = JsonNode.Parse(doc.RootElement.GetRawText()); }
        catch { n = null; }
        return _baseDocs[file] = n;
    }
    static double BaseNum(string file, string path, double d) => DevTunables.GetPath(BaseDoc(file), path) is JsonValue v && v.TryGetValue<double>(out var x) ? x : d;
    static string BaseStr(string file, string path, string d) => DevTunables.GetPath(BaseDoc(file), path) is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.TryGetValue<string>(out var s) ? s : d;
    static string[] KayModels() => DevTunables.GetPath(BaseDoc("avatar.json"), "kaykit.models") is JsonObject o ? o.Select(kv => kv.Key).Where(k => !k.StartsWith("_")).ToArray() : new[] { "knight", "barbarian", "mage", "ranger", "rogue", "rogueHooded" };
    /// <summary>Where env.json names a model (section paths), for the inspector's "used in" line.</summary>
    static List<string> Uses(string name)
    {
        var r = new List<string>();
        void Walk(JsonNode? x, string p)
        {
            if (r.Count > 12) return;
            switch (x)
            {
                case JsonObject o: foreach (var (k, v) in o) if (!k.StartsWith("_")) Walk(v, p == "" ? k : p + "." + k); break;
                case JsonArray a: for (int i = 0; i < a.Count; i++) Walk(a[i], p); break;
                case JsonValue v when v.GetValueKind() == JsonValueKind.String && v.TryGetValue<string>(out var s) && s == name: if (!r.Contains(p)) r.Add(p); break;
            }
        }
        Walk(BaseDoc("env.json"), "");
        return r;
    }
}

/// <summary>The live side of the inspector's edits: finds every node drawn from the edited entry and changes it in place.</summary>
public static class LabLive
{
    static SceneTree? Tree => Engine.GetMainLoop() as SceneTree;
    static IEnumerable<T> All<T>(string pattern = "*") where T : Node
    {
        if (Tree?.Root is not { } root) yield break;
        foreach (var n in root.FindChildren(pattern, "Node", true, false)) if (n is T t && GodotObject.IsInstanceValid(t)) yield return t;
    }
    static IEnumerable<T> Group<T>(string g) where T : Node
    {
        if (Tree == null) yield break;
        foreach (var n in Tree.GetNodesInGroup(g)) if (n is T t && GodotObject.IsInstanceValid(t)) yield return t;
    }

    /// <summary>Every KayKit body gets the proportions, height and held-item size again (avatar.json was reloaded).</summary>
    public static void Reshape() { foreach (var av in All<Avatar>("Avatar*")) av.KayReshape(); }

    public static void RebuildHero()
    {
        if (Player.Instance is { } p && GodotObject.IsInstanceValid(p) && !p.RebuildAvatar()) LabHook.Request("hero");
    }
    /// <summary>Villagers whose id, outfit or role is key (or all with "") get their character model again.</summary>
    public static void RebuildNpcs(string key)
    {
        foreach (var n in Group<Npc>("npcs"))
            if (key == "" || n.Id == key || n.Outfit == key || n.Role == key || key == "guard" && n.NpcName.StartsWith("Guard")) n.RebuildAvatar();
        AssetGallery.RebuildCharacters();
    }
    /// <summary>Monsters of a type drawn again from enemies.json (the world's and the gallery's).</summary>
    public static void RemakeMonsters(string type)
    {
        foreach (var e in Group<Enemy>("enemies")) if (e.Type == type) e.RemakeBody();
        AssetGallery.RemakeEnemies(type);
    }
    /// <summary>Animals using a creatures.json body drawn again.</summary>
    public static void RemakeCreatures(string proc)
    {
        foreach (var e in Group<Enemy>("enemies")) if (e.Def.Proc == proc) e.RemakeBody();
        AssetGallery.RemakeCreatures(proc);
    }

    /// <summary>Every held KayKit weapon of this kit model laid out again (weapons.json kaykit fit, models).</summary>
    public static void Refit(string kit)
    {
        var xf = KayKitWeapons.MeshXf(kit); if (xf == null) return;
        foreach (var n in All<Node3D>("KK_*"))
            if (n.HasMeta("kkKit") && n.GetMeta("kkKit").AsString() == kit && n.GetChildCount() > 0 && n.GetChild(0) is MeshInstance3D mi) mi.Transform = xf.Value;
    }
    public static void RefitAll()
    {
        foreach (var n in All<Node3D>("KK_*"))
            if (n.HasMeta("kkKit") && KayKitWeapons.MeshXf(n.GetMeta("kkKit").AsString()) is { } xf && n.GetChildCount() > 0 && n.GetChild(0) is MeshInstance3D mi) mi.Transform = xf;
    }

    /// <summary>avatar.json kaykit.holdNudge.&lt;hand&gt;[axis] moved by delta: every KayKit holder on that bone moves (model space at rest).</summary>
    public static void Nudge(string hand, int axis, float delta)
    {
        if (Mathf.Abs(delta) < 1e-6f) return;
        string bone = hand == "right" ? "hand_r" : hand == "left" ? "hand_l" : "lowerarm_l";
        var dv = Vector3.Zero; dv[axis] = delta;
        foreach (var av in All<Avatar>("Avatar*"))
        {
            if (!av.IsKay || av.Skel is not { } sk) continue;
            var off = Avatar.HoldXf(sk, bone, dv, Vector3.Zero).Origin;
            foreach (var slot in new[] { "weapon", "shield", "tool", "held" })
                foreach (var n in av.SlotNodes(slot))
                    if (n is Node3D h && GodotObject.IsInstanceValid(h) && h.HasMeta("bone") && h.GetMeta("bone").AsString() == bone) h.Position += off;
        }
    }
    /// <summary>avatar.json shieldSize: every held shield model grows by ratio.</summary>
    public static void ShieldSize(float ratio)
    {
        foreach (var av in All<Avatar>("Avatar*"))
            foreach (var n in av.SlotNodes("shield"))
                if (n is Node3D h && GodotObject.IsInstanceValid(h) && h.HasMeta("bone") && h.GetMeta("bone").AsString() == "lowerarm_l")
                    foreach (var c in h.GetChildren()) if (c is Node3D c3) { c3.Scale *= ratio; c3.Position *= ratio; }
        AssetGallery.ScaleTagged("shield:", ratio);
    }

    /// <summary>
    /// env.json modelScale: every placement of a kit model grows by ratio about its own origin, live (single meshes and MultiMesh
    /// instances, trees with swaying leaves too); the cached piece too, so new placements match. Breakables keep their height (their knob).
    /// </summary>
    public static void PropScale(string name, float ratio)
    {
        if (ratio <= 0 || Mathf.Abs(ratio - 1f) < 1e-5f || Kit.Get(name) is not { } p) return;
        var mesh = p.Mesh; var xf = p.Xf;
        var m = xf.AffineInverse() * new Transform3D(Basis.Identity.Scaled(Vector3.One * ratio), Vector3.Zero) * xf;
        Kit.LabRescale(name, ratio);
        if (Tree?.Root is not { } root) return;
        foreach (var n in root.FindChildren("*", "GeometryInstance3D", true, false))
        {
            if (n is MeshInstance3D mi && mi.Mesh != null && Flora.WindySource(mi.Mesh) == mesh)
            {
                if (UnderBreakable(mi)) continue;
                mi.Transform = mi.Transform * m;
            }
            else if (n is MultiMeshInstance3D mmi && mmi.Multimesh is { } mm && mm.Mesh != null && Flora.WindySource(mm.Mesh) == mesh)
                for (int i = 0; i < mm.InstanceCount; i++) mm.SetInstanceTransform(i, mm.GetInstanceTransform(i) * m);
        }
    }
    static bool UnderBreakable(Node n)
    {
        for (Node? a = n.GetParent(); a != null; a = a.GetParent())
        {
            if (a is Breakable) return true;
            if (a.HasMeta("lab") && a.GetMeta("lab").AsString().StartsWith("break:")) return true;
        }
        return false;
    }

    /// <summary>gather.json nodes.&lt;id&gt;.scale: the shared definition and every node of it (the world's and the gallery's).</summary>
    public static void GatherScale(string id, float s)
    {
        s = Mathf.Max(.05f, s);
        foreach (var d in GatherDb.Nodes) if (d.Id == id) d.Scale = s;
        foreach (var g in Group<Gatherable>("gather")) if (g.Def.Id == id) g.Scale = Vector3.One * s;
        foreach (var g in AssetGallery.Pieces<Gatherable>()) if (g.Def.Id == id) g.Scale = Vector3.One * s;
    }
    /// <summary>breakables.json types.&lt;key&gt;.height: the shared definition and every live prop of it.</summary>
    public static void BreakHeight(string key, float from, float to)
    {
        if (from <= 0 || to <= 0) return; float r = to / from;
        if (Breakables.Def(key) is { } d) d.Height = to;
        foreach (var b in Breakables.Live.ToList())
            if (GodotObject.IsInstanceValid(b) && b.R.Def.Key == key)
                foreach (var c in b.GetChildren()) if (c is Node3D c3 and not CollisionShape3D) { c3.Scale *= r; c3.Position *= r; }
        AssetGallery.ScaleTagged("break:" + key, r);
    }
    /// <summary>A thing with no data entry: only this node (or MultiMesh instance) changes, live.</summary>
    public static void NodeScale(LabTarget t, float r)
    {
        if (t.Mmi != null && GodotObject.IsInstanceValid(t.Mmi) && t.Mmi.Multimesh is { } mm && t.Inst >= 0 && t.Inst < mm.InstanceCount)
        {
            var x = mm.GetInstanceTransform(t.Inst); x.Basis = x.Basis.Scaled(Vector3.One * r); mm.SetInstanceTransform(t.Inst, x);
        }
        else if (t.Node != null && GodotObject.IsInstanceValid(t.Node)) t.Node.Scale *= r;
    }
}
