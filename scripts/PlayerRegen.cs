using Godot;

namespace TwinRealms;

/// <summary>
/// 2026-12-06 (the owner's play test: "natural regen costs hunger, separate from buffed regen"). The hero's regeneration in two parts:
/// NATURAL: the race's fixed numbers (data/races.json naturalRegen; never scaled by level, attributes or gear). It runs only while the
///   hero has food, eats food for what it restores (data/hunger.json regenCost), runs x wellFedMul when well fed and slower when hungry
///   (the "hunger" debuff, key natRegenP). At 0 food there is none, and health (never below 1) and mana drain instead.
/// BONUS: regenHp / regenMp (points per second) and stRegenP (% of the race's stamina rate) from attributes, gear, passives, skills and
///   buffs. Costs no food and works while starving.
/// Called every physics frame by the hero's body (Player.cs) and by shapeshift forms (PlayerForm.cs). No allocations.
/// </summary>
public partial class Player
{
    static bool _regenLoaded;
    static float _costHp = .08f, _costMp = .015f, _costSt = .002f, _wellFed = 75, _wellFedMul = 1.25f, _starveHp = .6f, _starveMp = 1f, _starveStMul = .35f;
    static void RegenLoad()
    {
        if (_regenLoaded) return; _regenLoaded = true;
        _wellFed = Hunger.F("wellFed", 75); _wellFedMul = Hunger.F("wellFedMul", 1.25f);
        _starveHp = Hunger.F("starveDps", .6f); _starveMp = Hunger.F("starveMpDps", 1f); _starveStMul = Hunger.F("starveStMul", .35f);
        using var doc = JsonUtil.Load("res://data/hunger.json");
        if (doc.RootElement.TryGetProperty("regenCost", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object)
        { _costHp = JsonUtil.F(c, "hp", _costHp); _costMp = JsonUtil.F(c, "mp", _costMp); _costSt = JsonUtil.F(c, "st", _costSt); }
    }

    /// <summary>How hard natural regeneration runs now: 0 starving, x wellFedMul well fed, x (1 + natRegenP%) when hungry.</summary>
    public static float NaturalMul()
    {
        RegenLoad();
        float m = Mathf.Max(0, 1 + StatPipeline.Key("natRegenP") / 100f);
        if (Hunger.Off) return m;
        float h = Hunger.Value;
        if (h <= 0) return 0;
        return h >= _wellFed ? m * _wellFedMul : m;
    }
    public static bool Starving => !Hunger.Off && Hunger.Value <= 0;

    /// <summary>The race's natural regeneration per second (fixed numbers, before the food multiplier).</summary>
    public static (float hp, float mp, float st) NaturalBase(PlayerStats d) { var r = Races.Get(d.Race); return (r.NatHp, r.NatMp, r.NatSt); }
    /// <summary>Bonus regeneration per second (attributes, gear, passives, skills, buffs; no food cost). Stamina's stRegenP is a % of the race's rate.</summary>
    public static (float hp, float mp, float st) BonusRegen(PlayerStats d, float stRegenP)
    {
        var ts = Game.TS;
        float hp = ts["regenHp"] + Tune.F("player.hpRegenBase", 0) + d.Vit * Tune.F("player.hpRegenPerVit", .008f);
        float mp = ts["regenMp"] + Tune.F("player.mpRegenBase", 0) + d.Mag * Tune.F("player.mpRegenPerMag", 0f);
        float st = Races.Get(d.Race).NatSt * stRegenP / 100f;
        return (hp, mp, st);
    }

    /// <summary>One frame of regeneration. stOk: stamina may refill now (not sprinting, blocking or attacking). stRegenP: the % bonus to stamina.</summary>
    void RegenTick(float dt, bool stOk, float stRegenP)
    {
        var d = Game.D; if (d == null || dt <= 0) return;
        RegenLoad();
        var (nh, nm, ns) = NaturalBase(d); float nat = NaturalMul(); bool starving = Starving;
        var (bh, bm, bs) = BonusRegen(d, stRegenP);
        float maxHp = d.MaxHp(), maxMp = d.MaxMp(), maxSt = d.MaxSt(), food = 0;
        // natural first, measured, so food pays only for what actually came back
        if (Hp > 0 && Hp < maxHp && nat > 0) { float g = Mathf.Min(maxHp - Hp, nh * nat * HealIn * dt); Hp += g; food += g * _costHp; }
        if (Mp < maxMp && nat > 0) { float g = Mathf.Min(maxMp - Mp, nm * nat * dt); Mp += g; food += g * _costMp; }
        if (stOk && St < maxSt)
        {
            // starving: stamina still trickles back (starveStMul) so the hero can walk to food, but it costs nothing
            float sm = starving ? _starveStMul : nat;
            float g = Mathf.Min(maxSt - St, ns * sm * dt); St += g; if (!starving) food += g * _costSt;
        }
        if (food > 0 && !Hunger.Off) Hunger.Value = Hunger.Value - food;
        // bonus: free
        if (Hp > 0) Hp = Mathf.Min(maxHp, Hp + bh * HealIn * dt);
        Mp = Mathf.Min(maxMp, Mp + bm * dt);
        if (stOk) St = Mathf.Clamp(St + bs * dt, 0, maxSt);
        // starving: health (never below 1) and mana drain
        if (starving && !Dead && !Arenas.Active)
        {
            if (Hp > 1) Hp = Mathf.Max(1, Hp - _starveHp * dt);
            Mp = Mathf.Max(0, Mp - _starveMp * dt);
        }
    }
}
