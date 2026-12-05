using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Wings: cape-slot items. Worn, they let the hero fly: press Jump in the air to take off, hold Jump to climb and Roll to dive;
/// flying drains stamina like sprinting and moves three times as fast as running. Each pair rolls its own random set of bonus stats
/// (tree stat keys, shown on the item and added to the stat table).
/// Golden Wings come from Scarletta's raid chest; each raid boss of data/raids.json gives its own kind (Item.WingKind) with its own
/// colours, speed, stamina drain and ability (PlayerRaidPerks.cs): Mireveil (monsters lose sight of you in flight), Sunscale
/// (faster and half the drain), Cinderwings (embers burn the monsters below), Rimefeather (a frost nova when you dive into the
/// ground), Bloomwings (you heal while you fly).
/// </summary>
public static class Wings
{
    public const string Name = "Golden Wings";
    /// <summary>The bonus pool: stat key and the range it rolls in at level 1 and its growth per level.</summary>
    static readonly (string key, float lo, float hi, float perLvl)[] Pool =
    {
        ("allP", 4, 8, .12f), ("crit", 3, 6, .05f), ("critD", 10, 20, .3f), ("aspd", 4, 8, .08f), ("move", 4, 8, .05f), ("hpP", 5, 10, .12f),
        ("mpP", 6, 12, .12f), ("cdr", 4, 8, .06f), ("leech", 1, 2, .02f), ("regenHp", 1, 3, .15f), ("evade", 3, 6, .05f), ("tenacity", 8, 15, .15f),
        ("skillP", 5, 10, .12f), ("healP", 6, 12, .12f), ("res_poison", 10, 20, .2f), ("armorPenP", 5, 10, .1f), ("magicPenP", 5, 10, .1f), ("castSpd", 5, 10, .08f),
    };

    static Item? Cape => Game.D.Eq.GetValueOrDefault("cape");
    public static bool Worn => Cape?.Wings == true;
    /// <summary>The worn wings' kind ("" = Golden Wings, or none worn).</summary>
    public static string Kind => Cape is { Wings: true } c ? c.WingKind ?? "" : "";
    /// <summary>Flight speed and stamina drain of the worn wings (1 = Golden Wings).</summary>
    public static float SpeedMul => Raids.ByWing(Kind)?.WingSpeed ?? 1f;
    public static float DrainMul => Raids.ByWing(Kind)?.WingDrain ?? 1f;
    /// <summary>The feather and edge colours of a pair of wings (Golden Wings when not a raid kind).</summary>
    public static (Color feather, Color edge) Colors(Item? it) => Raids.ByWing(it?.WingKind) is { } r ? (r.WingFeather, r.WingEdge) : (new Color(1f, .8f, .32f), new Color(1f, .93f, .6f));
    /// <summary>The ability line shown on the item ("" for Golden Wings).</summary>
    public static string Ability(Item it) => Raids.ByWing(it.WingKind)?.WingAbility ?? "";

    public static Item Make(int level, string kind = "")
    {
        var it = Items.Roll(level, 4f, "cape", 4, "");   // a legendary cape's defense and mana
        var rd = Raids.ByWing(kind);
        it.Name = rd?.WingName ?? Name; it.Wings = true; it.WingKind = rd != null ? kind : null; it.Elem = null; it.Mods = new Dictionary<string, float>();
        var pool = new List<int>(); for (int i = 0; i < Pool.Length; i++) pool.Add(i);
        int n = GD.RandRange(3, 5);
        for (int k = 0; k < n && pool.Count > 0; k++)
        {
            int pi = pool[GD.RandRange(0, pool.Count - 1)]; pool.Remove(pi); var (key, lo, hi, per) = Pool[pi];
            it.Mods[key] = Mathf.Round(((float)GD.RandRange(lo, hi) + per * level) * 10f) / 10f;
        }
        return it;
    }
}
