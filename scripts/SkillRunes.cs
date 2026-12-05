using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Skill Runes (data/runes_skill.json; 2026-12-05, they replace the modifier tree): one craftable rune item per skill modifier
/// ("srune_&lt;support&gt;", placed in a skill's rune slots, applied by Skills.Compute) and per basic attack modifier
/// ("srune_atk_&lt;mod&gt;", placed in a weapon class's rune slots, applied by Attacks.Resolve and the hit hooks below).
/// Runes are pack materials (PlayerStats.Mats). Taking a rune out of a slot puts it back in the pack (remove rule "return").
/// Not to be confused with the gear Inscription Runes of the Rune Table (another kind of rune, other ids).
/// </summary>
public static class SkillRunes
{
    public const string Prefix = "srune_", AtkPrefix = "srune_atk_";
    public sealed class Rune
    {
        public string Id = "", Name = "", Desc = "", Mod = "", Family = "", FamilyName = "", Elem = "";
        public bool Attack; public Color Col = Colors.White; public int Tier = 1, Req = 1;
        public Dictionary<string, int> Cost = new();
    }
    /// <summary>What an Attack Rune adds on a melee hit besides the Attacks.Resolve numbers (data/attacks.json mods: chain, cleave, leech, elem).</summary>
    public sealed class AtkExtra { public int Chain; public float ChainP, Cleave, CleaveP, Leech; public string Elem = ""; }

    static bool _loaded;
    static readonly Dictionary<string, Rune> _r = new(); static readonly List<string> _order = new();
    static readonly Dictionary<string, AtkExtra> _atkX = new();
    public static string Station = "rune", Tab = "srunes", TabName = "Skill runes", Remove = "return";
    public static float ChainRange = 7f;

    public static string IdFor(string support) => Prefix + support;
    public static string AtkIdFor(string mod) => AtkPrefix + mod;
    public static bool IsRune(string matId) => matId.StartsWith(Prefix);
    public static Rune? Get(string id) { Load(); return _r.GetValueOrDefault(id); }
    public static IEnumerable<Rune> All { get { Load(); foreach (var k in _order) yield return _r[k]; } }
    public static string NameOf(string id) => Get(id)?.Name ?? id;
    public static int Have(string id) => Game.D.Mats.GetValueOrDefault(id);

    public static void Load()
    {
        if (_loaded) return; _loaded = true;
        ModTree.Load();
        var baseC = new Dictionary<string, int>(); var tier2 = new Dictionary<string, int>();
        var fam = new Dictionary<string, Dictionary<string, int>>(); var elemC = new Dictionary<string, Dictionary<string, int>>(); var stEl = new Dictionary<string, string>();
        var over = new Dictionary<string, Dictionary<string, int>>(); int value = 25;
        static Dictionary<string, int> Cost(JsonElement e) { var d = new Dictionary<string, int>(); if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) d[p.Name] = p.Value.GetInt32(); return d; }
        if (FileAccess.FileExists("res://data/runes_skill.json"))
        {
            using var doc = JsonUtil.Load("res://data/runes_skill.json"); var r = doc.RootElement;
            Station = JsonUtil.S(r, "station", "rune"); Tab = JsonUtil.S(r, "tab", "srunes"); TabName = JsonUtil.S(r, "tabName", "Skill runes"); Remove = JsonUtil.S(r, "remove", "return");
            value = (int)JsonUtil.F(r, "value", 25);
            if (r.TryGetProperty("basicHit", out var bh)) ChainRange = JsonUtil.F(bh, "chainRange", 7f);
            if (r.TryGetProperty("cost", out var c))
            {
                if (c.TryGetProperty("base", out var b)) baseC = Cost(b);
                if (c.TryGetProperty("tier2", out var t2)) tier2 = Cost(t2);
                if (c.TryGetProperty("family", out var f)) foreach (var p in f.EnumerateObject()) fam[p.Name] = Cost(p.Value);
                if (c.TryGetProperty("element", out var el)) foreach (var p in el.EnumerateObject()) elemC[p.Name] = Cost(p.Value);
                if (c.TryGetProperty("statusElement", out var se)) foreach (var p in se.EnumerateObject()) stEl[p.Name] = p.Value.GetString() ?? "";
            }
            if (r.TryGetProperty("override", out var ov)) foreach (var p in ov.EnumerateObject()) if (!p.Name.StartsWith("_")) over[p.Name] = Cost(p.Value);
        }
        void Add(Rune ru)
        {
            var cost = new Dictionary<string, int>(baseC);
            void Plus(Dictionary<string, int>? x) { if (x != null) foreach (var (k, n) in x) cost[k] = cost.GetValueOrDefault(k) + n; }
            Plus(fam.GetValueOrDefault(ru.Family)); if (ru.Elem != "") Plus(elemC.GetValueOrDefault(ru.Elem)); if (ru.Tier >= 2) Plus(tier2);
            ru.Cost = over.TryGetValue(ru.Id, out var o) ? o : cost;
            _r[ru.Id] = ru; _order.Add(ru.Id);
        }
        // skill runes, in the families' order (data/modtree.json)
        foreach (var br in ModTree.Branches)
            foreach (var n in br.Nodes)
            {
                if (n.Attack) { if (Attacks.Mod(n.Id) is { } m) Add(AtkRune(m, br)); continue; }
                if (Skills.Sup(n.Id) is not { } sp) continue;
                string el = sp.Convert is "fire" or "frost" or "lightning" or "poison" or "holy" or "shadow" ? sp.Convert : "";
                if (el == "") foreach (var k in sp.Status.Keys) if (stEl.TryGetValue(k, out var e2) && e2 != "") { el = e2; break; }
                Add(new Rune
                {
                    Id = IdFor(sp.Id), Mod = sp.Id, Name = "Skill Rune: " + sp.Name, Desc = sp.Desc != "" ? sp.Desc : SupText(sp), Family = br.Id, FamilyName = br.Name,
                    Elem = el, Col = el != "" ? Dmg.TypeColor(el) : br.Col, Tier = Math.Max(1, sp.Cost), Req = sp.Req,
                });
            }
        // attack mods outside every lane
        foreach (var m in Attacks.Mods) if (!_r.ContainsKey(AtkIdFor(m.Id))) Add(AtkRune(m, null));
        // the extra on-hit keys of the attack mods
        using (var ad = JsonUtil.Load("res://data/attacks.json"))
            if (ad.RootElement.TryGetProperty("mods", out var ms))
                foreach (var p in ms.EnumerateObject())
                {
                    if (p.Name.StartsWith("_") || p.Value.ValueKind != JsonValueKind.Object) continue; var e = p.Value;
                    var x = new AtkExtra { Chain = (int)JsonUtil.F(e, "chain"), ChainP = JsonUtil.F(e, "chainP", 40), Cleave = JsonUtil.F(e, "cleave"), CleaveP = JsonUtil.F(e, "cleaveP", 35), Leech = JsonUtil.F(e, "leech"), Elem = JsonUtil.S(e, "elem") };
                    if (x.Chain > 0 || x.Cleave > 0 || x.Leech > 0 || x.Elem != "") _atkX[p.Name] = x;
                }
        foreach (var ru in _r.Values) if (ru.Attack && _atkX.TryGetValue(ru.Mod, out var ax) && ax.Elem != "") { ru.Elem = ax.Elem; ru.Col = Dmg.TypeColor(ax.Elem); }
        // the runes are pack materials (names, colours and prices for the pack, the merchant and the previews)
        GatherDb.Load(); AddMats(GatherDb.Mats, value);
    }
    static Rune AtkRune(AtkModDef m, ModTree.Branch? br) => new()
    {
        Id = AtkIdFor(m.Id), Mod = m.Id, Attack = true, Name = "Attack Rune: " + m.Name, Desc = m.Desc, Family = br?.Id ?? "arts", FamilyName = br?.Name ?? "Weapon Arts",
        Col = br?.Col ?? new Color("ff9a5a"), Tier = Math.Max(1, m.Cost), Req = m.Req,
    };
    static void AddMats(Dictionary<string, MatDef> mats, int value) { foreach (var ru in _r.Values) mats[ru.Id] = new MatDef { Id = ru.Id, Name = ru.Name, Value = value * ru.Tier, Col = ru.Col }; }

    /// <summary>A support's numbers as words, for runes whose modifier has no description.</summary>
    static string SupText(SupportDef s) => string.Join(", ", s.Num.Select(kv => $"{kv.Key} {kv.Value:+0;-0}"));

    // ---------------------------------------------------------------- the pack
    public static void Give(string id, int n) { if (n <= 0 || id == Prefix || id == AtkPrefix) return; var m = Game.D.Mats; m[id] = m.GetValueOrDefault(id) + n; }
    /// <summary>Takes one rune out of the pack; false when there is none.</summary>
    public static bool Take(string id)
    {
        var m = Game.D.Mats; if (m.GetValueOrDefault(id) <= 0) return false;
        m[id]--; if (m[id] <= 0) m.Remove(id); return true;
    }

    /// <summary>
    /// Once per save (flag "sys:skillrunes"): runes in slots that the new slot ranks no longer open go back to the pack, every unlocked
    /// skill or attack modifier not socketed anywhere becomes one rune in the pack, and the old unlocked lists empty. Socketed modifiers
    /// stay in their slots, now as runes. Nobody loses a modifier they had.
    /// </summary>
    public static void Migrate(PlayerStats d)
    {
        const string Flag = "sys:skillrunes";
        d.Flags ??= new(); if (d.Flags.ContainsKey(Flag)) return; Load();
        int given = 0;
        foreach (var st in d.Skills.Values)
        {
            st.Sup ??= new(); int open = Skills.Sockets(st.Rank);
            while (st.Sup.Count > open) { var s = st.Sup[^1]; if (s != "" && Skills.Sup(s) != null) { Give(IdFor(s), 1); given++; } st.Sup.RemoveAt(st.Sup.Count - 1); }
        }
        var socketed = new HashSet<string>(d.Skills.Values.SelectMany(s => s.Sup));
        foreach (var s in d.Supports ?? new()) if (!socketed.Contains(s) && _r.ContainsKey(IdFor(s))) { Give(IdFor(s), 1); given++; }
        var atkSock = new HashSet<string>((d.Attacks ?? new()).Values.Where(b => b != null).SelectMany(b => b.Mods));
        foreach (var m in d.AtkMods ?? new()) if (!atkSock.Contains(m) && _r.ContainsKey(AtkIdFor(m))) { Give(AtkIdFor(m), 1); given++; }
        d.Supports?.Clear(); d.AtkMods?.Clear();
        d.Flags[Flag] = given.ToString();
    }

    // ---------------------------------------------------------------- basic attacks
    /// <summary>Puts an Attack Rune in (or takes it out of) a weapon class's rune slots. Out: the rune goes back to the pack.</summary>
    public static string? SocketAtk(string wt, string mod)
    {
        var b = Attacks.Build(wt); var m = Attacks.Mod(mod); if (m == null) return "Unknown rune";
        if (b.Mods.Contains(mod)) { b.Mods.Remove(mod); Give(AtkIdFor(mod), 1); return null; }
        if (!m.Fits(wt)) return "Does not fit this weapon";
        if (b.Mods.Count >= Attacks.Sockets(b.Rank)) return "No free rune slot (rank the attack's mastery up for more)";
        if (!Take(AtkIdFor(mod)) && !Game.D.AtkMods.Contains(mod)) return $"You have no {NameOf(AtkIdFor(mod))}: craft one at a Rune Table";
        b.Mods.Add(mod); return null;
    }
    /// <summary>The on-hit extras of a weapon class's socketed Attack Runes (null = none).</summary>
    public static AtkExtra? Extra(string wt)
    {
        Load(); if (!Game.D.Attacks.TryGetValue(wt, out var b) || b == null || b.Mods.Count == 0) return null;
        AtkExtra? x = null;
        foreach (var id in b.Mods)
        {
            if (!_atkX.TryGetValue(id, out var e) || (Attacks.Mod(id) is { } m && !m.Fits(wt))) continue;
            x ??= new AtkExtra { ChainP = 0, CleaveP = 0 };
            x.Chain += e.Chain; if (e.Chain > 0) x.ChainP = Mathf.Max(x.ChainP, e.ChainP);
            if (e.Cleave > 0) { x.Cleave = Mathf.Max(x.Cleave, e.Cleave); x.CleaveP = Mathf.Max(x.CleaveP, e.CleaveP); }
            x.Leech += e.Leech; if (e.Elem != "") x.Elem = e.Elem;
        }
        return x;
    }
    /// <summary>Before a melee basic attack hit lands (PlayerCombat.HitEnemy): life steal and the elemental tint of the Attack Runes.</summary>
    public static void BeforeBasicHit(HitInfo hi, string wt)
    {
        var x = Extra(wt); if (x == null) return;
        hi.Leech += x.Leech;
        if (x.Elem != "") { hi.Type = x.Elem; hi.Fire |= x.Elem == "fire"; }
    }
    /// <summary>After a melee basic attack hit landed: the Attack Runes' chain arcs and cleave splash on the foes around the one struck.</summary>
    public static void AfterBasicHit(Node3D attacker, Enemy e, HitInfo hi, string wt)
    {
        var x = Extra(wt); if (x == null || (x.Chain <= 0 && x.Cleave <= 0) || !GodotObject.IsInstanceValid(attacker) || !attacker.IsInsideTree()) return;
        var col = Dmg.TypeColor(hi.Type).Lerp(Colors.White, .25f); var at = e.GlobalPosition;
        var done = new HashSet<ulong> { e.GetInstanceId() };
        var foes = new List<Enemy>(); foreach (var n in attacker.GetTree().GetNodesInGroup("enemies")) if (n is Enemy o && !o.Dead && o.Active && GodotObject.IsInstanceValid(o)) foes.Add(o);
        HitInfo Copy(float mul, Vector3 from) => new()
        {
            Damage = hi.Damage * mul, From = from, Crit = hi.Crit, Attacker = hi.Attacker, IsPlayer = true, Type = hi.Type, Statuses = hi.Statuses,
            Fire = hi.Fire, Kind = "", Poise = hi.Poise >= 0 ? hi.Poise * mul : -1, Remote = hi.Remote, Peer = hi.Peer,
        };
        if (x.Cleave > 0 && x.CleaveP > 0)
        {
            int hit = 0;
            foreach (var o in foes)
            {
                if (done.Contains(o.GetInstanceId()) || o.GlobalPosition.DistanceTo(at) > x.Cleave + o.Def.R) continue;
                done.Add(o.GetInstanceId()); o.TakeHit(Copy(x.CleaveP / 100f, at)); hit++;
            }
            if (hit > 0) Vfx.Ring(at + Vector3.Up * .08f, x.Cleave, col, .3f);
        }
        if (x.Chain > 0 && x.ChainP > 0)
        {
            var cur = at;
            for (int i = 0; i < x.Chain; i++)
            {
                Enemy? best = null; float bd = ChainRange * ChainRange;
                foreach (var o in foes) { if (done.Contains(o.GetInstanceId()) || o.Dead) continue; float dd = o.GlobalPosition.DistanceSquaredTo(cur); if (dd < bd) { bd = dd; best = o; } }
                if (best == null) break;
                done.Add(best.GetInstanceId()); var to = best.GlobalPosition;
                Vfx.Lightning(cur + Vector3.Up * 1.1f, to + Vector3.Up * 1.1f, col, .22f);
                best.TakeHit(Copy(x.ChainP / 100f, cur)); cur = to;
            }
        }
    }

    // ---------------------------------------------------------------- words and pictures
    /// <summary>The tooltip of a rune item: what it does, where it goes, how to take it out.</summary>
    public static string Tip(string id)
    {
        var ru = Get(id); if (ru == null) return "";
        string where = ru.Attack ? $"Attack Rune ({ru.FamilyName}): place it in a basic attack's rune slot (Basic attacks, {Inputs.KeyOf(Inputs.AttacksUi)})."
                                 : $"Skill Rune ({ru.FamilyName}): place it in a learned skill's rune slot (Skills, {Inputs.KeyOf(Inputs.SkillsUi)}). Fits every skill.";
        return $"{ru.Desc}\n{where}\nTaking it out puts it back in your pack.";
    }

    /// <summary>A rune item's picture (ItemPreview): a chunky carved stone tablet tinted by its family or element, with a glowing glyph.
    /// Skill Runes are rounded tablets, Attack Runes pointed shards.</summary>
    public static Node3D Stone(string id)
    {
        Load(); var ru = Get(id); var col = ru?.Col ?? new Color(.6f, .7f, 1f); bool atk = ru?.Attack ?? id.StartsWith(AtkPrefix);
        var root = new Node3D();
        var stone = new StandardMaterial3D { AlbedoColor = new Color(.42f, .42f, .46f).Lerp(col, .35f), Roughness = .85f };
        var rim = new StandardMaterial3D { AlbedoColor = new Color(.3f, .3f, .33f).Lerp(col, .2f), Roughness = .9f };
        var glow = new StandardMaterial3D { AlbedoColor = col.Lerp(Colors.White, .35f), EmissionEnabled = true, Emission = col, EmissionEnergyMultiplier = 2.2f, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
        var body = new Node3D { RotationDegrees = new Vector3(-14, 22, 0) }; root.AddChild(body);
        // the tablet: a squat six- (skill) or four-sided (attack) prism stood on its edge, facing the camera
        var slab = new CylinderMesh { TopRadius = atk ? .18f : .44f, BottomRadius = atk ? .5f : .5f, Height = .22f, RadialSegments = atk ? 4 : 6, Rings = 1 };
        body.AddChild(new MeshInstance3D { Mesh = slab, MaterialOverride = stone, RotationDegrees = new Vector3(90, 0, atk ? 45 : 0), Scale = new Vector3(1f, 1f, atk ? 1.45f : 1.2f) });
        body.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = atk ? .2f : .47f, BottomRadius = atk ? .53f : .53f, Height = .12f, RadialSegments = atk ? 4 : 6, Rings = 1 }, MaterialOverride = rim, RotationDegrees = new Vector3(90, 0, atk ? 45 : 0), Scale = new Vector3(1f, 1f, atk ? 1.45f : 1.2f), Position = new Vector3(0, 0, -.06f) });
        // the glyph: a few glowing strokes on the front face, picked from the id so every rune looks a little different
        uint h = 2166136261; foreach (char ch in id) h = (h ^ ch) * 16777619;
        void Stroke(float x0, float y0, float x1, float y1)
        {
            var a = new Vector2(x0, y0); var b = new Vector2(x1, y1); var mid = (a + b) / 2f; float len = a.DistanceTo(b), ang = Mathf.Atan2(b.Y - a.Y, b.X - a.X);
            body.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(len, .055f, .03f) }, MaterialOverride = glow, Position = new Vector3(mid.X, mid.Y, .125f), Rotation = new Vector3(0, 0, ang) });
        }
        Stroke(0, -.3f, 0, .3f);   // the stave every glyph shares
        switch (h % 5)
        {
            case 0: Stroke(0, .3f, .2f, .12f); Stroke(0, .1f, .2f, -.08f); break;            // ᚠ
            case 1: Stroke(0, .3f, .2f, .12f); Stroke(.2f, .12f, 0, -.05f); break;           // ᚦ-like
            case 2: Stroke(-.18f, .2f, .18f, -.02f); Stroke(.18f, .2f, -.18f, -.02f); break; // a cross on the stave
            case 3: Stroke(0, .3f, -.18f, .1f); Stroke(0, .3f, .18f, .1f); break;            // ᛏ
            default: Stroke(0, .05f, .2f, -.15f); Stroke(0, .05f, -.2f, -.15f); Stroke(0, .3f, .16f, .18f); break;
        }
        // a soft halo so the colour reads at icon size
        body.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = .07f, Height = .14f }, MaterialOverride = glow, Position = new Vector3(0, -.32f, .12f) });
        return root;
    }
}
