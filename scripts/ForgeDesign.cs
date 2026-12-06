using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;

namespace TwinRealms;

/// <summary>A generated shape added to a forged weapon (a gem, a spike, a ring...): placed on the design grid, made of one material.</summary>
public sealed class ForgeStamp
{
    /// <summary>Kind (ForgeDesign.StampKinds); X2 = column in half cells (2 x column + 1 = a cell's middle, 16 = the weapon's centre line); Y = row.</summary>
    public string Kind = "gem", Mat = "crystal"; public int X2 = 16, Y, Size = 1, Rot; public bool Flip;
    public float X => X2 * .5f;
    public ForgeStamp Copy() => new() { Kind = Kind, Mat = Mat, X2 = X2, Y = Y, Size = Size, Rot = Rot, Flip = Flip };
}

/// <summary>One material the forge designer can make a part of: the pack material it costs, its look and how strong it is.</summary>
public sealed class ForgeMat
{
    public string Key = "", Name = "", MatId = ""; public Color Col; public float Metal, Rough = .6f, Emit, Tier = 1; public int Rar; public string? Elem;
    /// <summary>Grid cells one unit of the material makes.</summary>
    public int PerUnit = 10;
}

/// <summary>
/// A weapon drawn in the forge designer (UiForge.cs): a 16 x 32 grid seen from the flat side, the blade or head up, the hand on row
/// HandRow. Each cell is empty or one of four parts (blade / head, guard, grip, pommel); each part has a material; stamps add generated
/// shapes. ForgeMesh turns it into the weapon's mesh (grip at the origin, along -Z like Weapons.Build); the packed text (Encode) is
/// saved on the item (Item.Forge), so it persists, goes to friends with the roster and is drawn wherever the item is held.
/// </summary>
public sealed class ForgeDesign
{
    public const int W = 16, H = 32, HandRow = 5;
    public const byte Empty = 0, Blade = 1, Guard = 2, Grip = 3, Pommel = 4;
    public static readonly string[] PartNames = { "", "Blade / head", "Guard", "Grip", "Pommel" };
    public static readonly (string id, string name, string about)[] StampKinds =
    {
        ("gem", "Gem", "a cut gem set into the part"), ("orb", "Orb", "a round orb (staff heads, pommels)"), ("spike", "Spike", "a cone pointing the way it is turned"),
        ("ring", "Ring", "a ring lying flat on the weapon"), ("crescent", "Crescent", "a crescent blade or moon"), ("wing", "Wing", "a swept wing or feather"),
        ("fuller", "Fuller / inlay", "a groove of another metal along the blade"), ("rivets", "Rivets", "a pair of rivet heads"),
    };

    public string Wt = "sword";
    public byte[] Cells = new byte[W * H];
    /// <summary>Material key (ForgeDesign.Mats) for parts 1..4 (index part - 1).</summary>
    public string[] PartMat = { "iron", "iron", "leather", "iron" };
    public List<ForgeStamp> Stamps = new();

    public static bool In(int x, int y) => x >= 0 && y >= 0 && x < W && y < H;
    public byte this[int x, int y] { get => In(x, y) ? Cells[y * W + x] : Empty; set { if (In(x, y)) Cells[y * W + x] = value; } }
    public string MatOf(int part) => part >= 1 && part <= 4 ? PartMat[part - 1] : "iron";
    public int Count(byte part) { int n = 0; foreach (var c in Cells) if (c == part) n++; return n; }
    public int Painted { get { int n = 0; foreach (var c in Cells) if (c != Empty) n++; return n; } }
    public int TopRow { get { for (int y = H - 1; y >= 0; y--) for (int x = 0; x < W; x++) if (this[x, y] != Empty) return y; return -1; } }
    public int BottomRow { get { for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (this[x, y] != Empty) return y; return -1; } }
    public void Clear() { Array.Clear(Cells); Stamps.Clear(); }
    public ForgeDesign Copy() { var d = new ForgeDesign { Wt = Wt, Cells = (byte[])Cells.Clone(), PartMat = (string[])PartMat.Clone() }; foreach (var s in Stamps) d.Stamps.Add(s.Copy()); return d; }

    // ---------------------------------------------------------------- materials
    public static readonly List<ForgeMat> Mats = new()
    {
        new() { Key = "wood", Name = "Wood", MatId = "timber", Col = new Color("8a5a32"), Rough = .85f, Tier = .55f, PerUnit = 12 },
        new() { Key = "leather", Name = "Leather", MatId = "hide", Col = new Color("6b4428"), Rough = .9f, Tier = .5f, PerUnit = 12 },
        new() { Key = "iron", Name = "Iron", MatId = "ironbar", Col = new Color("9aa2ac"), Metal = .8f, Rough = .45f, Tier = 1f },
        new() { Key = "steel", Name = "Steel", MatId = "steelbar", Col = new Color("c8d0dc"), Metal = .85f, Rough = .3f, Tier = 1.3f, Rar = 1 },
        new() { Key = "gold", Name = "Gold", MatId = "bar_gold", Col = new Color("f0c850"), Metal = .9f, Rough = .3f, Tier = 1.1f, Rar = 1 },
        new() { Key = "silver", Name = "Silver", MatId = "silverbar", Col = new Color("e8eef4"), Metal = .9f, Rough = .25f, Tier = 1.6f, Rar = 2 },
        new() { Key = "crystal", Name = "Rift Crystal", MatId = "crystal", Col = new Color("5fe1ff"), Rough = .15f, Emit = 1.2f, Tier = 1.6f, Rar = 2, PerUnit = 8 },
        new() { Key = "mithril", Name = "Mithril", MatId = "mithrilbar", Col = new Color("8fe0e8"), Metal = .9f, Rough = .25f, Tier = 2f, Rar = 3 },
        new() { Key = "runed", Name = "Runed Steel", MatId = "runedbar", Col = new Color("ffb85a"), Metal = .85f, Rough = .3f, Emit = .35f, Tier = 2.5f, Rar = 4 },
        new() { Key = "ember", Name = "Ember Core", MatId = "embercore", Col = new Color("ff6a2a"), Rough = .3f, Emit = 1.4f, Tier = 1.5f, Rar = 2, Elem = "fire", PerUnit = 8 },
        new() { Key = "frost", Name = "Frost Core", MatId = "frostcore", Col = new Color("7fdcff"), Rough = .2f, Emit = 1.2f, Tier = 1.5f, Rar = 2, Elem = "frost", PerUnit = 8 },
        new() { Key = "storm", Name = "Storm Core", MatId = "stormcore", Col = new Color("c8a8ff"), Rough = .25f, Emit = 1.3f, Tier = 1.5f, Rar = 2, Elem = "storm", PerUnit = 8 },
        new() { Key = "venom", Name = "Venom Core", MatId = "venomcore", Col = new Color("7ae05a"), Rough = .3f, Emit = 1.2f, Tier = 1.5f, Rar = 2, Elem = "venom", PerUnit = 8 },
        new() { Key = "shadow", Name = "Shadow Core", MatId = "shadowcore", Col = new Color("8a5ad8"), Rough = .3f, Emit = 1.1f, Tier = 1.5f, Rar = 2, Elem = "shadow", PerUnit = 8 },
    };
    public static ForgeMat Mat(string key) => Mats.Find(m => m.Key == key) ?? Mats[2];

    // ---------------------------------------------------------------- types
    /// <summary>The weapon types the forge can draw: every melee type, staves and wands (not bows and thrown weapons, not fists or whips).</summary>
    public static List<string> Types() => Weapons.Types.Where(t => t is not ("unarmed" or "whip" or "tool") && (!Weapons.Get(t).Ranged || t is "staff" or "wand")).ToList();
    /// <summary>Hand to the top of the grid in metres: the type's longest drawn length (weapons.json size.maxLen).</summary>
    public static float Length(string wt)
    {
        float def = wt switch { "staff" => 1.8f, "wand" => .6f, _ => Weapons.Get(wt).Hands > 1 ? 1.7f : 1.1f };
        return Weapons.MaxLen(wt, def);
    }
    /// <summary>Cell height (along the weapon) and width (across it) in metres. Long weapons get tall cells, so shafts stay slim.</summary>
    public static (float along, float across) CellSize(string wt) { float cs = Length(wt) / (H - HandRow - .5f); return (cs, Mathf.Min(cs, .04f)); }

    /// <summary>The template a type starts from.</summary>
    public static string Family(string wt) => wt switch
    {
        "dagger" or "kunai" => "Dagger",
        "greatsword" or "colossal" or "katana" => "Greatsword",
        "axe" or "greataxe" or "colossalaxe" => "Axe",
        "mace" or "warhammer" or "flail" or "colossalhammer" => "Mace",
        "spear" or "halberd" or "scythe" => "Spear",
        "staff" or "wand" => "Staff",
        _ => "Sword",
    };
    public static readonly string[] Templates = { "Sword", "Greatsword", "Dagger", "Axe", "Mace", "Spear", "Staff" };
    /// <summary>Whether a type's blade part is drawn with thin edges (blades and axe heads) or blunt (mace heads, staff heads).</summary>
    public bool Edged => Family(Wt) is "Sword" or "Greatsword" or "Dagger" or "Axe" or "Spear";

    void Box(byte part, int x0, int x1, int y0, int y1) { for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) this[x, y] = part; }
    /// <summary>Replaces the drawing with one of the starting templates (the materials stay as chosen).</summary>
    public void ApplyTemplate(string name)
    {
        Clear();
        switch (name)
        {
            case "Greatsword":
                Box(Pommel, 6, 9, 0, 1); Box(Grip, 7, 8, 2, 8); Box(Guard, 2, 13, 9, 9); Box(Guard, 6, 9, 10, 10);
                Box(Blade, 5, 10, 11, 27); Box(Blade, 6, 9, 28, 29); Box(Blade, 7, 8, 30, 31);
                Stamps.Add(new ForgeStamp { Kind = "fuller", Mat = PartMat[0], X2 = 16, Y = 18, Size = 3 }); break;
            case "Dagger":
                Box(Pommel, 6, 9, 0, 1); Box(Grip, 7, 8, 2, 6); Box(Guard, 4, 11, 7, 7);
                Box(Blade, 6, 9, 8, 15); Box(Blade, 7, 8, 16, 17); break;
            case "Axe":
                Box(Pommel, 6, 9, 0, 1); Box(Grip, 7, 8, 2, 17); Box(Guard, 6, 9, 18, 27);
                Box(Blade, 10, 11, 19, 26); Box(Blade, 12, 12, 18, 27); Box(Blade, 13, 13, 17, 28); Box(Blade, 14, 14, 16, 29);
                Box(Blade, 3, 5, 21, 24); this[2, 22] = Blade; this[2, 23] = Blade;
                Stamps.Add(new ForgeStamp { Kind = "rivets", Mat = "iron", X2 = 16, Y = 22 }); break;
            case "Mace":
                Box(Pommel, 6, 9, 0, 1); Box(Grip, 7, 8, 2, 19); Box(Guard, 6, 9, 20, 20);
                Box(Blade, 5, 10, 21, 27); Box(Blade, 4, 11, 23, 25); Box(Blade, 6, 9, 28, 28);
                foreach (var (x2, y, r) in new[] { (7, 24, 3), (25, 24, 1), (16, 29, 0) }) Stamps.Add(new ForgeStamp { Kind = "spike", Mat = PartMat[0], X2 = x2, Y = y, Rot = r }); break;
            case "Spear":
                Box(Pommel, 7, 8, 0, 0); Box(Grip, 7, 8, 1, 24); Box(Guard, 6, 9, 25, 25);
                Box(Blade, 5, 10, 26, 27); Box(Blade, 6, 9, 28, 29); Box(Blade, 7, 8, 30, 31); break;
            case "Staff":
                Box(Pommel, 7, 8, 0, 0); Box(Grip, 7, 8, 1, 25); Box(Guard, 6, 9, 26, 26);
                Box(Blade, 5, 10, 27, 27); Box(Blade, 4, 5, 28, 30); Box(Blade, 10, 11, 28, 30); Box(Blade, 5, 10, 31, 31);
                Stamps.Add(new ForgeStamp { Kind = "orb", Mat = "crystal", X2 = 16, Y = 29, Size = 2 }); break;
            default:   // Sword
                Box(Pommel, 6, 9, 0, 1); Box(Grip, 7, 8, 2, 7); Box(Guard, 3, 12, 8, 8);
                Box(Blade, 6, 9, 9, 25); Box(Blade, 7, 8, 26, 27);
                Stamps.Add(new ForgeStamp { Kind = "gem", Mat = "crystal", X2 = 16, Y = 8 }); break;
        }
    }
    /// <summary>A fresh design for a type: its family's template and fitting materials.</summary>
    public static ForgeDesign For(string wt)
    {
        var d = new ForgeDesign { Wt = wt }; string f = Family(wt);
        d.PartMat = f switch { "Axe" or "Spear" or "Mace" => new[] { "iron", "iron", "wood", "iron" }, "Staff" => new[] { "wood", "gold", "wood", "gold" }, _ => new[] { "iron", "iron", "leather", "iron" } };
        d.ApplyTemplate(f); return d;
    }

    // ---------------------------------------------------------------- packing (Item.Forge)
    /// <summary>"F1;type;m1,m2,m3,m4;cells (two cells a byte, base64);stamps (kind,x2,y,size,rot,flip,mat ~ ...)".</summary>
    public string Encode()
    {
        var b = new byte[W * H / 2]; for (int i = 0; i < b.Length; i++) b[i] = (byte)((Cells[2 * i] & 15) | ((Cells[2 * i + 1] & 15) << 4));
        var sb = new StringBuilder("F1;").Append(Wt).Append(';').Append(string.Join(",", PartMat)).Append(';').Append(Convert.ToBase64String(b)).Append(';');
        sb.Append(string.Join("~", Stamps.Select(s => $"{s.Kind},{s.X2},{s.Y},{s.Size},{s.Rot},{(s.Flip ? 1 : 0)},{s.Mat}")));
        return sb.ToString();
    }
    public static ForgeDesign? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            var p = text.Split(';'); if (p.Length < 4 || p[0] != "F1") return null;
            var d = new ForgeDesign { Wt = p[1] }; var m = p[2].Split(',');
            for (int i = 0; i < 4 && i < m.Length; i++) d.PartMat[i] = Mats.Exists(x => x.Key == m[i]) ? m[i] : "iron";
            var b = Convert.FromBase64String(p[3]);
            for (int i = 0; i < b.Length && 2 * i + 1 < d.Cells.Length; i++) { d.Cells[2 * i] = (byte)Math.Min(4, b[i] & 15); d.Cells[2 * i + 1] = (byte)Math.Min(4, (b[i] >> 4) & 15); }
            if (p.Length > 4 && p[4] != "")
                foreach (var s in p[4].Split('~'))
                {
                    var f = s.Split(','); if (f.Length < 7 || !StampKinds.Any(k => k.id == f[0])) continue;
                    d.Stamps.Add(new ForgeStamp { Kind = f[0], X2 = Math.Clamp(int.Parse(f[1]), 0, 2 * W), Y = Math.Clamp(int.Parse(f[2]), 0, H - 1), Size = Math.Clamp(int.Parse(f[3]), 1, 3), Rot = int.Parse(f[4]) & 3, Flip = f[5] == "1", Mat = Mats.Exists(x => x.Key == f[6]) ? f[6] : "iron" });
                    if (d.Stamps.Count >= MaxStamps) break;
                }
            return d;
        }
        catch { return null; }
    }
    public const int MaxStamps = 24;

    static readonly Dictionary<string, ForgeDesign?> _cache = new();
    public static bool Has(Item? it) => it != null && it.Slot == "weapon" && !string.IsNullOrEmpty(it.Forge);
    /// <summary>The design of a forged item (decoded once per packed text), or null.</summary>
    public static ForgeDesign? Of(Item? it)
    {
        if (!Has(it)) return null; string k = it!.Forge!;
        if (!_cache.TryGetValue(k, out var d)) { if (_cache.Count > 128) _cache.Clear(); _cache[k] = d = Decode(k); }
        return d;
    }

    // ---------------------------------------------------------------- checks, cost and stats
    /// <summary>Why the design cannot be forged yet, or null when it can.</summary>
    public string? Problem()
    {
        if (Count(Blade) < 4) return "Paint at least 4 cells of blade / head.";
        if (this[7, HandRow] != Grip && this[8, HandRow] != Grip) return $"The grip must cross the hand row (the marked row, columns 8 and 9 in the middle).";
        if (Count(Grip) < 3) return "Paint at least 3 cells of grip.";
        if (TopRow <= HandRow + 2) return "The weapon must reach well above the hand.";
        return null;
    }
    /// <summary>Gold and pack materials for this design: every part's cells in its material (PerUnit cells a unit), one unit per stamp.</summary>
    public (int gold, Dictionary<string, int> mats) Cost(int level)
    {
        var mats = new Dictionary<string, int>();
        for (byte part = 1; part <= 4; part++)
        {
            int n = Count(part); if (n == 0) continue; var fm = Mat(MatOf(part));
            mats[fm.MatId] = mats.GetValueOrDefault(fm.MatId) + Math.Max(1, Mathf.CeilToInt(n / (float)fm.PerUnit));
        }
        foreach (var s in Stamps) { var fm = Mat(s.Mat); mats[fm.MatId] = mats.GetValueOrDefault(fm.MatId) + s.Size; }
        int gold = 40 + level * 8 + Painted / 2 + Stamps.Count * 15;
        gold = (int)(gold * Math.Max(.5f, 1 + StatPipeline.Key("smithCost") / 100f));
        return (gold, mats);
    }
    /// <summary>The item's size factor from how far the weapon reaches up the grid (within weapons.json size.min..max).</summary>
    public float SizeFactor()
    {
        var (mn, mx) = Weapons.SizeRange; int top = TopRow; if (top < 0) return 1f;
        float frac = Mathf.Clamp((top - HandRow + 1f) / (H - HandRow), 0, 1);
        return Mathf.Round(Mathf.Lerp(mn, mx, Mathf.Clamp((frac - .5f) / .5f, 0, 1)) * 100f) / 100f;
    }
    /// <summary>The rarity a forged weapon gets: from the blade / head's material.</summary>
    public int Rarity() => Mat(MatOf(Blade)).Rar;
    /// <summary>The element: the first element core used (the blade first, then stamps, then the other parts).</summary>
    public string? Element()
    {
        if (Mat(MatOf(Blade)).Elem is { } e) return e;
        foreach (var s in Stamps) if (Mat(s.Mat).Elem is { } se) return se;
        for (byte p = 2; p <= 4; p++) if (Count(p) > 0 && Mat(MatOf(p)).Elem is { } pe) return pe;
        return null;
    }
    static readonly float[] RarRef = { 1f, 1.25f, 1.55f, 1.95f, 2.45f };
    /// <summary>Damage factor against an ordinary weapon of the same rarity: the blade's material, a little from the other parts and the spikes.</summary>
    public float DamageMul()
    {
        int rar = Rarity(); float blade = Mat(MatOf(Blade)).Tier / RarRef[Math.Clamp(rar, 0, 4)];
        float rest = 0; int n = 0; for (byte p = 2; p <= 4; p++) if (Count(p) > 0) { rest += Mat(MatOf(p)).Tier; n++; }
        float others = n > 0 ? rest / n : 1f;
        int spikes = Math.Min(6, Stamps.Count(s => s.Kind is "spike" or "crescent"));
        return Mathf.Clamp(blade, .45f, 1.35f) * (.9f + .1f * Mathf.Clamp(others, .5f, 2f)) * (1f + .03f * spikes);
    }

    // ---------------------------------------------------------------- measurements (2026-12-06: length, width, weight, reach, family)
    /// <summary>Density of a material in g/cm3 (game values: gold is kept wieldable).</summary>
    public static float Dens(string key) => key switch
    {
        "wood" => .7f, "leather" => .9f, "iron" => 7.8f, "steel" => 7.85f, "gold" => 11f, "silver" => 10.5f, "crystal" => 2.6f,
        "mithril" => 3.2f, "runed" => 7f, _ => 4f,
    };
    /// <summary>What the drawing measures: hand to tip and overall length, the widest row of the blade / head (m), the weight (kg) from
    /// every painted cell's volume and its part's material (blades thin, grips and pommels thick), and where the weight sits (balance:
    /// metres above the hand).</summary>
    public (float reach, float length, float width, float weight, float balance) Measure()
    {
        var (cs, cw) = CellSize(Wt); int top = TopRow, bot = BottomRow; if (top < 0) return (0, 0, 0, 0, 0);
        float w = 0, moment = 0; int widest = 0;
        for (int y = 0; y < H; y++)
        {
            int rowBlade = 0;
            for (int x = 0; x < W; x++)
            {
                byte p = this[x, y]; if (p == Empty) continue; if (p == Blade) rowBlade++;
                float thick = p switch { Blade => .0035f, Guard => .008f, Grip => .016f, _ => .014f };
                float kg = cs * cw * thick * Dens(MatOf(p)) * 1000f; w += kg; moment += kg * (y - HandRow) * cs;
            }
            widest = Math.Max(widest, rowBlade);
        }
        foreach (var s in Stamps) w += .03f * s.Size * Dens(s.Mat);
        return ((top - HandRow + .5f) * cs, (top - bot + 1) * cs, widest * cw, w, w > 0 ? moment / w : 0);
    }
    /// <summary>The family the drawn shape reads as (Sword, Greatsword, Dagger, Axe, Mace, Spear), from the blade / head's size, how far up
    /// the handle it sits and whether it hangs to one side; and the weapon type of that family (from the types allowed).</summary>
    public (string family, string type) GuessType(List<string> types)
    {
        int minY = H, maxY = -1, minX = W, maxX = -1, n = 0; float sx = 0;
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (this[x, y] == Blade) { n++; sx += x; minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); }
        if (n == 0) return ("", Wt);
        int bh = maxY - minY + 1, bw = maxX - minX + 1, shaft = minY - HandRow; float off = Math.Abs(sx / n - (W - 1) * .5f);
        string fam = shaft > 10 && bh <= 12 ? (off > 1.5f ? "Axe" : bw >= 6 ? "Mace" : "Spear") : bh <= 9 ? "Dagger" : bh >= 18 ? "Greatsword" : "Sword";
        bool big = TopRow >= 26;
        string[] want = fam switch
        {
            "Axe" => big ? new[] { "greataxe", "axe" } : new[] { "axe", "greataxe" },
            "Mace" => big ? new[] { "warhammer", "mace" } : new[] { "mace", "warhammer" },
            "Spear" => new[] { "spear", "halberd" }, "Dagger" => new[] { "dagger", "kunai" },
            "Greatsword" => new[] { "greatsword", "katana" }, _ => new[] { "sword" },
        };
        foreach (var t in want) if (types.Contains(t)) return (fam, t);
        return (fam, Wt);
    }
    /// <summary>For combat and hitboxes (read only): the forged weapon's reach in metres from the hand, the blade's width, its weight and
    /// how it swings: reach / arc / speed factors as Weapons.Sized applies them to the swing (from Item.Size, which the design sets).</summary>
    public static (float reachM, float widthM, float weightKg, float reachMul, float arcMul, float speedMul)? HitboxOf(Item? it)
    {
        if (Of(it) is not { } d) return null; var m = d.Measure();
        return (m.reach, m.width, m.weight, Weapons.SizeReach(it), Weapons.SizeArc(it), Weapons.SizeSpeed(it));
    }
    /// <summary>Damage from weight against the type's usual weight: heavier hits a little harder (up to +15%), lighter a little softer (to -15%).</summary>
    public float WeightMul()
    {
        var m = Measure(); if (m.weight <= 0) return 1f;
        float usual = Family(Wt) switch { "Dagger" => .5f, "Greatsword" => 2.6f, "Axe" => 2f, "Mace" => 2.4f, "Spear" => 2f, "Staff" => 1.6f, _ => 1.3f };
        return Mathf.Clamp(1f + .15f * Mathf.Log(m.weight / usual) / Mathf.Log(2f), .85f, 1.15f);
    }

    /// <summary>A new weapon item from this design at this level.</summary>
    public Item MakeItem(int level, string name)
    {
        int rar = Rarity(); string? elem = Element();
        var it = Items.Roll(level, 0, "weapon", rar, elem ?? "", Wt);
        it.Wt = Wt; it.Model = null; it.Size = SizeFactor();
        it.Dmg = Math.Max(1, Mathf.RoundToInt(it.Dmg * DamageMul() * WeightMul()));
        int gems = Math.Min(6, Stamps.Count(s => s.Kind is "gem" or "orb"));
        if (gems > 0) { it.Mp += 4 * gems; if (it.Sp > 0) it.Sp = (float)Math.Round(it.Sp * (1 + .05f * gems), 3); }
        string fallback = $"Forged {Mat(MatOf(Blade)).Name} {Weapons.Get(Wt).Name}";
        name = (name ?? "").Trim(); it.Name = name != "" ? (name.Length > 32 ? name[..32] : name) : fallback;
        it.Forge = Encode();
        return it;
    }
}
