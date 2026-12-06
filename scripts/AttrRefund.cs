using System;
using System.Collections.Generic;

namespace TwinRealms;

/// <summary>
/// 2026-12-06 (the owner's play test): heroes get more attribute points per level (data/progression.json levelUp.attr, now 3) and
/// the attributes map differently (stamina on Vitality, move speed flat on Agility, mana regen on Wisdom). Older heroes are refunded
/// once on load: every attribute goes back to 5 + race + class, and AttrPts = (level - 1) x points per level, to spend again.
/// </summary>
public static class AttrRefund
{
    public const int Version = 1;
    static readonly string[] Ids = { "str", "dex", "vit", "mag", "wis", "agi", "lck", "end" };
    /// <summary>Heroes refunded this session (the Character window says so once).</summary>
    public static readonly HashSet<string> Done = new();

    /// <summary>What a hero of this race and class starts an attribute at.</summary>
    public static int Base(PlayerStats d, string id) => 5 + Classes.Get(d.Class).Attr.GetValueOrDefault(id) + Races.Get(d.Race).Attr.GetValueOrDefault(id);

    public static void Migrate(PlayerStats d)
    {
        if (d.AttrVer >= Version) return;
        d.AttrVer = Version;
        try
        {
            foreach (var id in Ids) d.AddAttr(id, Base(d, id) - d.AttrOf(id));
            Progression.Load(); d.AttrPts = Math.Max(0, d.Level - 1) * Progression.AttrPerLevel;
            Done.Add(d.Name);
        }
        catch (Exception e) { Godot.GD.PushWarning("attribute refund: " + e.Message); }
    }
}
