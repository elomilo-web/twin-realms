using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Bonus stats on epic and legendary gear (Item.Mods, in tree stat keys, added to the stat table while worn and stacking across
/// items): epic rolls 2 to 4, legendary 3 to 5. The pool covers damage of every kind, defences, health and mana, cooldowns, speeds,
/// crits, life steal, resistances, experience, gold find and luck. Values grow with item level and are higher on legendaries.
/// The smith can reroll them (same number of stats). Luck is pooled across the party (Luck.Party).
/// </summary>
public static class Affixes
{
    /// <summary>key, value range at level 1, growth per item level.</summary>
    static readonly (string key, float lo, float hi, float per)[] Pool =
    {
        // damage
        // (2026-12-06 play-test stat audit: % growth per item level roughly halved, so a level-50 legendary roll is ~10-15%, not 20-40%;
        //  big % stays on uniques, sets, wings, buffs and runes)
        ("allP", 2, 4, .05f), ("meleeP", 3, 6, .07f), ("rangedP", 3, 6, .07f), ("spellP", 3, 6, .07f), ("skillP", 3, 6, .06f), ("powerP", 4, 8, .08f), ("finisherP", 4, 8, .08f),
        ("physicalP", 3, 7, .08f), ("fireP", 3, 7, .08f), ("frostP", 3, 7, .08f), ("lightningP", 3, 7, .08f), ("poisonP", 3, 7, .08f), ("shadowP", 3, 7, .08f), ("holyP", 3, 7, .08f),
        ("crit", 1, 2, .025f), ("critD", 5, 10, .12f), ("armorPenP", 3, 6, .05f), ("magicPenP", 3, 6, .05f), ("aoeP", 4, 8, .08f), ("statusP", 5, 10, .1f),
        // speed and cooldowns (move is flat m/s now: it and every normal source together stop at +25% of the base run, StatPipeline.FoldMove)
        ("aspd", 2, 4, .04f), ("castSpd", 3, 6, .05f), ("cdr", 2, 4, .03f), ("moveFlat", .1f, .2f, .003f), ("reach", 4, 8, .06f),
        // defences and resources (hp, def, mr, regenHp on the 2026-12-05 x0.4 number scale)
        ("hp", 2.4f, 5.6f, .88f), ("hpP", 3, 7, .1f), ("mp", 5, 12, 1.6f), ("mpP", 3, 7, .1f), ("st", 5, 12, .4f), ("def", .8f, 2, .24f), ("mr", 1.2f, 2.8f, .2f),
        ("regenHp", .4f, 1, .048f), ("regenMp", .8f, 2, .08f), ("leech", .5f, 1.5f, .02f), ("mleech", .5f, 1.5f, .02f), ("evade", 2, 4, .04f), ("tenacity", 5, 12, .15f), ("block", 4, 8, .1f), ("thorns", 4, 10, .12f),
        ("res_fire", 6, 14, .15f), ("res_frost", 6, 14, .15f), ("res_lightning", 6, 14, .15f), ("res_poison", 6, 14, .15f), ("res_shadow", 6, 14, .15f), ("res_holy", 6, 14, .15f),
        ("healP", 5, 10, .12f), ("healIn", 4, 8, .08f),
        // fortune
        ("xpP", 3, 8, .08f), ("goldP", 6, 15, .2f), ("luck", 4, 10, .12f),
        // A-14: attribute points (they count like points spent on that attribute; data/stats.json "attributes"), buff duration, gear wear
        ("wis", 1, 3, .06f), ("agi", 1, 3, .06f), ("lck", 1, 3, .06f), ("end", 1, 3, .06f), ("wil", 1, 3, .06f), ("per", 1, 3, .06f), ("cha", 1, 3, .06f), ("fth", 1, 3, .06f), ("buffDurP", 5, 10, .12f), ("wearP", -20, -10, -.1f),
    };

    /// <summary>How many bonus stats an item of this rarity rolls: epic 2-4, legendary 3-5 (none below epic).</summary>
    public static int CountFor(int rar) => rar >= 4 ? GD.RandRange(3, 5) : rar == 3 ? GD.RandRange(2, 4) : 0;

    /// <summary>Gives a new item its bonus stats.</summary>
    public static void Roll(Item it) { int n = CountFor(it.Rar); if (n > 0) Fill(it, n); }
    /// <summary>The smith's reroll: the same number of stats, freshly picked and rolled (honing still applies on top).</summary>
    public static void Reroll(Item it) { int n = it.Mods?.Count ?? 0; if (n > 0) Fill(it, n); }

    static void Fill(Item it, int n)
    {
        it.Mods = new Dictionary<string, float>(); var idx = new List<int>(); for (int i = 0; i < Pool.Length; i++) idx.Add(i);
        float rarMul = it.Rar >= 4 ? 1.3f : 1f, honed = Mathf.Pow(1 + HonePer, it.Up);
        for (int k = 0; k < n && idx.Count > 0; k++)
        {
            int pi = idx[GD.RandRange(0, idx.Count - 1)]; idx.Remove(pi); var (key, lo, hi, per) = Pool[pi];
            float v = ((float)GD.RandRange(lo, hi) + per * Mathf.Max(0, it.Lvl - 1)) * rarMul * honed;
            it.Mods[key] = Round(key, v);
        }
    }
    /// <summary>Flat stats round to whole numbers; percentages to one decimal.</summary>
    // (2026-12-05 number scale: health, armor, magic resist and health regen x0.4; armor and magic resist now keep one decimal)
    public static float Round(string key, float v) => key is "hp" or "mp" or "st" or "wis" or "agi" or "lck" or "end" or "wil" or "per" or "cha" or "fth" ? Mathf.Round(v) : key == "moveFlat" ? Mathf.Round(v * 100f) / 100f : Mathf.Round(v * 10f) / 10f;

    /// <summary>Each smith hone (+1 to +10) raises the item's base stats and bonus stats by this share.</summary>
    public const float HonePer = .08f;
}

/// <summary>
/// Luck: more items drop, and rarer ones. Every hero's luck (from their gear) is pooled across the party: everyone's drops use the
/// party's total, so luck stacks per item and per player.
/// </summary>
public static class Luck
{
    /// <summary>Our own luck plus every party member's (or just ours outside a party).</summary>
    public static float Party()
    {
        float l = Game.TS["luck"]; var net = Net.I;
        if (Net.Active && net != null && net.MyParty is { } p) foreach (var id in p.Members) if (id != Net.MyId && net.Players.GetValueOrDefault(id) is { } pi) l += pi.Luck;
        return Mathf.Max(0, l);
    }
    /// <summary>Luck for a drop the host rolls on behalf of a hero (their party's total).</summary>
    public static float ForPeer(long peer)
    {
        var net = Net.I; if (!Net.Active || net == null || peer == Net.MyId) return Party();
        var party = net.PartyOf(peer); float l = 0;
        if (party != null) { foreach (var id in party.Members) l += id == Net.MyId ? Game.TS["luck"] : net.Players.GetValueOrDefault(id)?.Luck ?? 0; }
        else l = net.Players.GetValueOrDefault(peer)?.Luck ?? 0;
        return Mathf.Max(0, l);
    }
    /// <summary>Item drop chance with luck (each point of luck = +1% more often).</summary>
    public static float Chance(float c, float luck) => Mathf.Min(1f, c * (1 + luck / 100f));
    /// <summary>Loot bonus with luck (rarer items: 25 luck = one point of loot bonus).</summary>
    public static float Bonus(float b, float luck) => b + luck / 25f;
}
