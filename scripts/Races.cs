using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

public class RaceDef
{
    public string Id = "", Name = "", Desc = ""; public int Pts;
    /// <summary>2026-12-06: natural regeneration per second (races.json naturalRegen; fixed, costs food; PlayerRegen.cs).</summary>
    public float NatHp = .5f, NatMp = 1.2f, NatSt = 24f;
    public Dictionary<string, int> Attr = new(); public Dictionary<string, float> Mods = new();
    public List<PassiveDef> Passives = new();   // the racial passive (F-35)
    public Appearance Look = new();
    /// <summary>The skin colours (rrggbb) the character creator offers for this race (races.json look.tones); the race's own skin comes first.</summary>
    public List<string> Tones = new();
}

/// <summary>Playable races from data/races.json: attributes, permanent bonuses, racial passive and appearance (body proportions, attachments).</summary>
public static class Races
{
    static readonly Dictionary<string, RaceDef> _d = new(); public static readonly List<string> Order = new();
    public static RaceDef Get(string id) { Load(); return _d.TryGetValue(id, out var r) ? r : _d["human"]; }
    public static IEnumerable<RaceDef> All { get { Load(); foreach (var k in Order) yield return _d[k]; } }

    static void Load()
    {
        if (_d.Count > 0) return;
        using var doc = JsonUtil.Load("res://data/races.json");
        var nat = doc.RootElement.TryGetProperty("naturalRegen", out var nr) && nr.ValueKind == JsonValueKind.Object ? nr : default;
        foreach (var p in doc.RootElement.GetProperty("races").EnumerateObject())
        {
            var e = p.Value; var r = new RaceDef { Id = p.Name, Name = JsonUtil.S(e, "n", p.Name), Desc = JsonUtil.S(e, "d"), Pts = (int)JsonUtil.F(e, "pts") };
            if (nat.ValueKind == JsonValueKind.Object)
            {
                var dfl = nat.TryGetProperty("default", out var dv) ? dv : default; var own = nat.TryGetProperty(p.Name, out var ov) ? ov : dfl;
                float N(string k, float d0) => own.ValueKind == JsonValueKind.Object ? JsonUtil.F(own, k, dfl.ValueKind == JsonValueKind.Object ? JsonUtil.F(dfl, k, d0) : d0) : d0;
                r.NatHp = N("hp", .5f); r.NatMp = N("mp", 1.2f); r.NatSt = N("st", 24f);
            }
            if (e.TryGetProperty("a", out var a)) foreach (var x in a.EnumerateObject()) r.Attr[x.Name] = x.Value.GetInt32();
            if (e.TryGetProperty("mods", out var m)) foreach (var x in m.EnumerateObject()) r.Mods[x.Name] = x.Value.GetSingle();
            r.Passives = PassiveDef.List(e, "passive");
            if (e.TryGetProperty("look", out var l))
            {
                Color C(string k, Color d) => l.TryGetProperty(k, out var v) ? Color.FromHtml(v.GetString() ?? "") : d;
                bool B(string k) => l.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
                // true = the classic kind; a string names the kind
                string K(string k, string classic) => !l.TryGetProperty(k, out var v) ? "" : v.ValueKind == JsonValueKind.True ? classic : v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                string ears = K("ears", "pointy"), horns = K("horns", "curl");
                r.Look = new Appearance { Skin = C("skin", r.Look.Skin), Hair = C("hair", r.Look.Hair), Eyes = C("eyes", r.Look.Eyes), Height = JsonUtil.F(l, "height", 1), Bulk = JsonUtil.F(l, "bulk", 1),
                    PointyEars = ears != "", Tusks = B("tusks"), Beard = B("beard"), Horns = horns != "", GlowEyes = B("glow"),
                    HeadScale = JsonUtil.F(l, "head", 1), Ears = ears, HornKind = horns, Tail = K("tail", "fox"), Wings = K("wings", "fae") };
                r.Tones.Add(r.Look.Skin.ToHtml(false));
                if (l.TryGetProperty("tones", out var tn) && tn.ValueKind == JsonValueKind.Array)
                    foreach (var x in tn.EnumerateArray())
                        if (x.ValueKind == JsonValueKind.String && Creator.TryHex(x.GetString(), out var tc) && !r.Tones.Contains(tc.ToHtml(false))) r.Tones.Add(tc.ToHtml(false));
            }
            _d[p.Name] = r; Order.Add(p.Name);
        }
    }

    /// <summary>Appearance for the hero: race body plus the class colours.</summary>
    public static Appearance Look(PlayerStats d) { var ap = LookFor(d.Race, d.Class, d.Body == "female"); Creator.Apply(ap, d.Look); return ap; }   // + the hero's own creator choices (F-36)

    /// <summary>Appearance of a race and class (the hero, character creation, dev lineups).</summary>
    public static Appearance LookFor(string race, string cls, bool female)
    {
        var ap = Get(race).Look.Copy(); var c = Classes.Get(cls);
        ap.Female = female; ap.Class = cls; ap.Race = race; ap.Tunic = c.Tunic; ap.Cape = c.Cape; ap.Pants = c.Tunic.Darkened(.6f).Lerp(new Color(.25f, .2f, .18f), .5f);
        return ap;
    }
}
