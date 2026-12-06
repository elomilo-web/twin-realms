using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;

namespace TwinRealms;

/// <summary>
/// The damage and defence formulas in one place (docs/STAT_MATH.md). Combat (Player.TakeHit, Enemy.Incoming through Dmg.Mitigate,
/// Progression.ArmorTaken) and every tooltip (item cards, the Character window's Combat section, skill cards) call these, so what a
/// tooltip promises is what a blow does.
///
/// The number scale (2026-12-05, data/stats.json "scale"): every absolute number (health, weapon and item damage, armor, magic resist,
/// flat penetration, health regeneration, spell base damage, the reference hero monsters are measured against) was multiplied by one
/// factor, 0.4, at its source. Percentages, multipliers, attribute POINTS, mana and stamina are unchanged, so time to kill, the share of
/// health a blow takes and the worth of a stat point are exactly what they were. Items saved before carry no scale mark and are
/// rescaled once when they are read (Item.OnDeserialized, MigrateItem).
/// </summary>
public static class DamageMath
{
    // ------------------------------------------------------------------ the scale (data/stats.json "scale")
    static bool _loaded; static float _scale = .4f, _enemyK = 40f; static int _ver = 1;
    static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/stats.json"); var r = doc.RootElement;
        if (!r.TryGetProperty("scale", out var s) || s.ValueKind != System.Text.Json.JsonValueKind.Object) return;
        _scale = Mathf.Clamp(JsonUtil.F(s, "factor", _scale), .01f, 1f); _ver = (int)JsonUtil.F(s, "version", _ver); _enemyK = Mathf.Max(1f, JsonUtil.F(s, "enemyArmorK", _enemyK));
    }
    /// <summary>The factor every absolute number was multiplied by (0.4): an old-scale number x Scale = the new one.</summary>
    public static float Scale { get { Load(); return _scale; } }
    /// <summary>The scale version items and heroes are marked with once they are on the current scale (Item.Sv, PlayerStats.StatScale).</summary>
    public static int Version { get { Load(); return _ver; } }
    /// <summary>The K of a monster's armor: damage taken = K / (K + armor). 40 armor halves a blow.</summary>
    public static float EnemyArmorK { get { Load(); return _enemyK; } }

    // ------------------------------------------------------------------ the hero's defences
    /// <summary>The hero's armor K against an attacker of this level: k + perLevel x level (data/progression.json scaling.armor).</summary>
    public static float ArmorK(int attackerLvl) => Progression.ArmorK(attackerLvl);
    /// <summary>Share of a blow the hero takes through this much armor: K / (K + armor).</summary>
    public static float ArmorTaken(float armor, int attackerLvl) { float k = ArmorK(attackerLvl); return k / (k + Mathf.Max(0, armor)); }
    /// <summary>Damage armor stops, 0..1: armor / (armor + K).</summary>
    public static float ArmorCut(float armor, int lvl) => 1f - ArmorTaken(armor, lvl);
    /// <summary>The hero's resist against non-physical damage: half the armor plus magic resist.</summary>
    public static float HeroMagicResist(PlayerStats d) => d.Defense() * .5f + StatPipeline.Key("mr");
    /// <summary>The hero's resistance % to a damage type, as it counts (capped at 75%).</summary>
    public static float HeroResPct(string type) => Mathf.Clamp(StatPipeline.Key("res_" + type), -100, 75);
    /// <summary>
    /// The share of a monster's blow of this type that reaches the hero (before block, statuses and shields): physical through armor;
    /// fire, frost, lightning, poison, shadow and holy through half the armor plus magic resist, then the type's resistance %; true damage whole.
    /// </summary>
    public static float HeroTakenMul(PlayerStats d, string type, int attackerLvl)
    {
        if (type == "true") return 1f;
        if (type == "physical" || type == "") return ArmorTaken(d.Defense(), attackerLvl);
        return ArmorTaken(HeroMagicResist(d), attackerLvl) * (1 - HeroResPct(type) / 100f);
    }

    // ------------------------------------------------------------------ monsters' defences (the hero's blows)
    /// <summary>
    /// A blow on a monster. Physical damage is reduced by armor, every other type by magic resist: x K / (K + R) for R >= 0 and
    /// x (2 - K / (K - R)) below 0 (negative armor makes it take more), K = data/stats.json scale.enemyArmorK. Penetration first removes a
    /// percentage, then a flat amount. Then the per-type resistance % (capped at 90%, negative = weakness). "true" damage ignores all of it.
    /// </summary>
    public static float Mitigate(float raw, string type, float armor, float mr, float resPct, float pen, float penP, float mpen, float mpenP)
    {
        if (type == "true") return raw;
        bool phys = type == "physical"; float r = phys ? armor : mr, k = EnemyArmorK;
        float eff = r * (1 - Mathf.Clamp(phys ? penP : mpenP, 0, 100) / 100f) - (phys ? pen : mpen);
        float mult = eff >= 0 ? k / (k + eff) : 2f - k / (k - eff);
        return raw * mult * (1 - Mathf.Clamp(resPct, -100, 90) / 100f);
    }
    /// <summary>The hero's own type bonus on a blow (fireP, physicalP...), applied by the monster as it is struck (Enemy.AttackerRaw).</summary>
    public static float TypeBonus(string type) => 1 + StatPipeline.Key((type == "" ? "physical" : type) + "P") / 100f;

    /// <summary>Mana a blow of this much damage restores through mana leech %. Mana stayed on the old number scale, so damage counts / Scale
    /// (the same mana per blow as before the x0.4 rescale).</summary>
    public static float ManaLeech(float dmg) => dmg / Scale * Game.TS["mleech"] / 100f;

    // ------------------------------------------------------------------ the hero's weapon
    /// <summary>Damage added per attribute point by a weapon class (its data/weapons.json scaling x its damage factor).</summary>
    public static float PerPoint(WeaponDef w, string attr) => (attr switch { "str" => w.Str, "dex" => w.Dex, "mag" => w.Mag, _ => 0f }) * w.Dmg;
    static bool Magic(WeaponDef w) => w.Id is "wand" or "staff";
    /// <summary>"STR 72%, DEX 12%": what a weapon class scales with, per point (bows and crossbows ignore Magic; wands and staves only use it).</summary>
    public static string ScalingText(WeaponDef w)
    {
        var l = new List<string>();
        foreach (var a in new[] { "str", "dex", "mag" })
        {
            if (Magic(w) && a != "mag") continue; if (w.Ranged && !Magic(w) && a == "mag") continue;
            float p = PerPoint(w, a); if (p > .0001f) l.Add($"{a.ToUpper()} {Pct(p)}");
        }
        return l.Count > 0 ? string.Join(", ", l) : "nothing";
    }
    static string Pct(float f) { float p = f * 100f; return (Mathf.Abs(p - Mathf.Round(p)) < .05f ? p.ToString("0", CultureInfo.InvariantCulture) : p.ToString("0.#", CultureInfo.InvariantCulture)) + "%"; }
    /// <summary>Flat base every blow of this class starts from (data/tuning.json game.player weaponBase / magicWeaponBase).</summary>
    public static float WeaponBase(WeaponDef w) => Magic(w) ? Tune.F("player.magicWeaponBase", 1.6f) : Tune.F("player.weaponBase", 2f);
    /// <summary>A weapon's own damage range, before the hero's attributes and bonuses: (base + item damage) x class factor, +-10%.</summary>
    public static (float lo, float hi) ItemRange(Item it)
    {
        var w = Weapons.Get(it.Wt ?? "sword"); float b = (WeaponBase(w) + (Durability.Broken(it) ? 0 : it.Dmg)) * w.Dmg;
        return (b * .9f, b * 1.1f);
    }
    /// <summary>The hero's weapon hit with this weapon in the main hand (null = bare fists), before crits and the monster's armor: the stat
    /// pipeline's wpnDmg line (StatPipeline.WeaponPreview), times the hero's type bonus (physicalP).</summary>
    public static float HitWith(PlayerStats d, Item? weapon) => StatPipeline.WeaponPreview(d, weapon).Value * TypeBonus("physical");
    /// <summary>The hero's current weapon hit (what a 1.0x swing deals before crits and armor).</summary>
    public static float Hit(PlayerStats d) => d.WpnDmg() * TypeBonus("physical");
    /// <summary>Crit chance of a weapon class for this hero (0..1): the hero's chance plus the class's own crit bonus.</summary>
    public static float CritChance(PlayerStats d, WeaponDef w) => Mathf.Clamp(d.CritChance() + w.Crit / 100f, 0, 1);
    /// <summary>The average blow with crits folded in: hit x (1 + chance x (mult - 1)).</summary>
    public static float WithCrits(float hit, float chance, float mult) => hit * (1 + Mathf.Clamp(chance, 0, 1) * (mult - 1));

    /// <summary>
    /// The light chain of a weapon class, timed the way Player.TryAttack times it: each step's swing (data dur x the class weight / (attack
    /// speed x weapon speed x size x step speed)) plus its recovery / attack speed. Returns attacks per second and the average damage factor.
    /// </summary>
    public static (float perSec, float avgMul) Chain(PlayerStats d, WeaponDef w, Item? it)
    {
        float aspd = Mathf.Clamp(d.AtkSpeed(), .2f, Tune.F("attack.maxSpeed", 2.5f)), time = 0, mul = 0; int n;
        float minSwing = Tune.F("attack.minSwing", .24f), minRec = Tune.F("attack.minRecover", .06f), weight = Player.SwingWeight(w, false), size = Weapons.SizeSpeed(it);
        bool styled = Attacks.HasStyle(w.Id);
        n = styled ? Math.Max(1, Attacks.Build(w.Id).Chain.Count) : Math.Max(1, w.Combo.Count);
        for (int i = 0; i < n; i++)
        {
            float dur, dm, spd = 1, rec;
            if (styled) { var st = Attacks.Resolve(w, i, false); dur = st.Def.Dur; dm = st.Def.Dmg; spd = st.Speed; rec = st.Recover; }
            else if (w.Combo.Count > 0) { var a = w.Combo[i % w.Combo.Count]; dur = a.Dur; dm = a.Dmg; rec = a.Finisher ? .32f : .05f; }
            else { dur = .5f; dm = 1; rec = .05f; }
            time += Mathf.Max(minSwing, dur * weight / (aspd * w.Speed * size * spd)) + Mathf.Max(minRec, rec / aspd); mul += dm;
        }
        return (time > 0 ? n / time : 0, mul / n);
    }
    /// <summary>Damage per second of light chains against an unarmored foe: hit x average step factor x crits x attacks per second.</summary>
    public static float Dps(PlayerStats d, Item? weapon)
    {
        var w = Weapons.Get(weapon?.Wt ?? "unarmed"); var (ps, am) = Chain(d, w, weapon);
        return WithCrits(HitWith(d, weapon), CritChance(d, w), d.CritMult()) * am * ps;
    }

    // ------------------------------------------------------------------ item cards (ItemTip.Show)
    /// <summary>
    /// What an item does in combat, for its card: a weapon's damage range and type, what it scales with, the hero's hit with it, crit,
    /// attacks per second and DPS (with the worn weapon's for comparison); armor's cut of physical damage and health's share of the bar.
    /// </summary>
    public static List<(string text, int size, Color col)> TipLines(PlayerStats d, Item it, Item? worn)
    {
        var l = new List<(string, int, Color)>(); var hi = new Color(1f, .86f, .55f); var tx = new Color(.88f, .92f, 1f); var dim = new Color(.7f, .74f, .8f);
        if (it.Slot.StartsWith("pet_") || it.Slot == "tool" || it.Slot == "") return l;   // pet gear is on the pets' own scale
        if (it.Slot == "weapon" && !string.IsNullOrEmpty(it.Wt))
        {
            var w = Weapons.Get(it.Wt!); var (lo, hi2) = ItemRange(it);
            l.Add(($"Damage {lo:0}-{hi2:0} (physical)", 14, hi));
            l.Add(($"Scales with: {ScalingText(w)} of your points", 13, tx));
            float hit = HitWith(d, it), ch = CritChance(d, w), dps = Dps(d, it); var (ps, _) = Chain(d, w, it);
            string vs = worn != null && worn != it && worn.Slot == "weapon" ? $"   (worn: ~{HitWith(d, worn):0})" : "";
            l.Add(($"Your hit: ~{hit:0} ({hit * .9f:0}-{hit * 1.1f:0}) before enemy armor{vs}", 13, tx));
            l.Add(($"Crit: {ch * 100:0}% for x{d.CritMult():0.##}", 13, tx));
            string vd = worn != null && worn != it && worn.Slot == "weapon" ? $"   (worn: {Dps(d, worn):0})" : "";
            l.Add(($"{ps:0.0} attacks per second, DPS ~{dps:0}{vd}", 13, tx));
            l.Add(($"Armor {N(EnemyArmorK)} on a foe halves it", 11, dim));
        }
        if (it.Def != 0 && it.Slot != "weapon")
        {
            // the cut this piece adds at the hero's level: damage taken with it against without it
            var inSlot = d.Eq.GetValueOrDefault(it.Slot); float w0 = inSlot != null && !Durability.Broken(inSlot) ? inSlot.Def : 0;
            float without = Mathf.Max(0, d.Defense() - w0), with = without + it.Def; int L = d.Level;
            float cut = 1f - ArmorTaken(with, L) / ArmorTaken(without, L);
            l.Add(($"+{it.Def} Armor (= -{cut * 100:0.#}% physical damage at your level)", 13, tx));
        }
        if (it.Hp != 0) l.Add(($"+{it.Hp} Health (= {it.Hp / Mathf.Max(1, d.MaxHp()) * 100:0.#}% of your health)", 13, tx));
        return l;
    }

    // ------------------------------------------------------------------ skills
    /// <summary>A skill's expected hit (before crits and the monster's armor): Skills.Compute's damage x the hero's type bonus.</summary>
    public static float SkillHit(SkillCalc c) => c.Dmg * TypeBonus(c.Type);
    /// <summary>What a skill's damage is made of, in words: "150% weapon damage" or "6.4 + 1.3 per level, x1.24 spell power".</summary>
    public static string SkillScaling(SkillDef k, PlayerStats d)
    {
        if (k.Scale == "weapon") return $"{k.Mult * 100:0}% weapon damage";
        if (k.Dmg <= 0 && k.Lvl <= 0) return "";
        return $"{N(k.Dmg)} + {N(k.Lvl)} per level = {N(k.Dmg + k.Lvl * d.Level)}, x{d.SpellPow():0.00} spell power";
    }

    // ------------------------------------------------------------------ the number scale: older saves
    /// <summary>Stat-table keys that are absolute numbers (rescaled with health and damage). Every other key is a %, a chance, a flag or attribute points.</summary>
    public static readonly HashSet<string> AbsKeys = new() { "hp", "def", "mr", "armorPen", "magicPen", "regenHp", "magToDmg", "magToBow", "strToBow" };
    /// <summary>
    /// An item read from JSON without the scale mark (saved before 2026-12-05): damage, defense and health x Scale (whole numbers, at
    /// least 1 when it had any), absolute bonus stats x Scale. Mana, spell power and percentages stay. Pet gear and tools keep their numbers
    /// (pets have their own scale).
    /// </summary>
    public static void MigrateItem(Item it)
    {
        if (it.Sv >= Version) return;
        it.Sv = Version;
        if (it.Slot.StartsWith("pet_") || it.Slot == "tool") return;
        float s = Scale;
        static int R(int v, float s) => v == 0 ? 0 : v > 0 ? Math.Max(1, (int)MathF.Round(v * s)) : (int)MathF.Round(v * s);
        it.Dmg = R(it.Dmg, s); it.Def = R(it.Def, s); it.Hp = R(it.Hp, s);
        if (it.Mods != null) foreach (var k in it.Mods.Keys.ToList()) if (AbsKeys.Contains(k)) it.Mods[k] = Affixes.Round(k, it.Mods[k] * s);
    }
    /// <summary>Once per hero (PlayerStats.StatScale): marks the hero as on the current scale. Items rescale themselves when read; nothing
    /// else a hero saves is an absolute damage or health number (attributes are points, gold and experience are not on this scale).</summary>
    public static void MigrateHero(PlayerStats d)
    {
        if (d.StatScale >= Version) return;
        void All(IEnumerable<Item?>? l) { if (l != null) foreach (var it in l) if (it != null) MigrateItem(it); }
        All(d.Eq?.Values); All(d.Inv); All(d.Stash); All(d.BoxTools); if (d.Chests != null) foreach (var c in d.Chests.Values) All(c);
        d.StatScale = Version;
    }

    // ------------------------------------------------------------------ plain words
    static string N(float v) => v.ToString(Mathf.Abs(v) >= 100 ? "0" : Mathf.Abs(v) >= 10 ? "0.#" : "0.##", CultureInfo.InvariantCulture);
    /// <summary>"Armor 40 = 51% less physical damage from level-12 foes".</summary>
    public static string ArmorWords(float armor, int lvl) => $"{N(armor)} armor = {ArmorCut(armor, lvl) * 100:0}% less physical damage from level {lvl} foes";
    /// <summary>How a derived stat of the Character window is worked out, in plain words with this hero's numbers (shown on hover).</summary>
    public static string Explain(PlayerStats d, string id)
    {
        float T(string k, float def) => Tune.F("player." + k, def);
        var w = Weapons.Get(d.WType()); int L = d.Level;
        switch (id)
        {
            case "maxHp": return $"Health = {N(T("hpBase", 40))} + {N(T("hpPerLevel", 3.2f))} per level + {N(T("hpPerVit", 2.8f))} per Vitality + gear health, then + health % bonuses.";
            case "defense": return $"Armor = {N(T("defensePerVit", .2f))} per Vitality + gear defense + armor bonuses.\nA monster's blow is cut by armor / (armor + K), K = {N(ArmorK(1) - Progression.ArmorPerLevel)} + {N(Progression.ArmorPerLevel)} x its level (K {N(ArmorK(L))} at your level {L}).\n{ArmorWords(d.Defense(), L)}.";
            case "mr": return $"Magic resist = half your armor + magic resist bonuses. Fire, frost, lightning, poison, shadow and holy blows are cut like armor cuts physical ones, then by that type's resistance % (at most 75%).";
            case "wpnDmg": return $"Weapon hit = ({N(WeaponBase(w))} base + item damage + scaling: {ScalingText(w)} of your points) x {N(w.Dmg)} {w.Name} factor, then x melee / bow / spell %, x {w.Name.ToLower()} %, x all damage %.\nEach combo step multiplies it (x0.8 to x2), crits multiply it by your crit damage, then the foe's armor cuts it: K / (K + armor), K = {N(EnemyArmorK)}.";
            case "critChance": return $"Crit chance = {T("critBase", .05f) * 100:0}% + {T("critPerDex", .005f) * 100:0.#}% per Dexterity + crit bonuses (+ the weapon's own: {w.Name} +{w.Crit:0}%).";
            case "critMult": return $"A crit deals x{d.CritMult():0.##}: base x{T("critDamage", 1.8f):0.##} + crit damage bonuses.";
            case "spellPow": return $"Spell power = x1 + {T("spellPerMag", .08f):0.##} per Magic + {T("spellPerLevel", .02f):0.##} per level, then x spell % bonuses. A spell hits for (its base + its per-level part x your level) x spell power.";
            case "atkSpeed": return $"Attack speed = x1 + {T("attackSpeedPerDex", .012f) * 100:0.#}% per Dexterity + attack speed %. Swings and their recovery are divided by it.";
            case "dps": return "DPS = your hit x the chain's average step factor x (1 + crit chance x (crit damage - 1)) x attacks per second, before the foe's armor.";
        }
        return "";
    }
}
