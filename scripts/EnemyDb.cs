using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

public class EnemyDef
{
    public string N { get; set; } = "Enemy";
    public string Kind { get; set; } = "hum";
    public float Hp { get; set; } = 40;
    public float Dmg { get; set; } = 6;
    public float Spd { get; set; } = 4;
    public float Aggro { get; set; } = 20;
    public float Reach { get; set; } = 2.2f;
    public float Wind { get; set; } = 0.5f;
    public float Cd { get; set; } = 1.2f;
    public int Xp { get; set; } = 10;
    public float R { get; set; } = 0.45f;
    public float Scale { get; set; } = 1f;
    public int Color { get; set; } = 0x888888;
    public bool Boss { get; set; }
    public bool Slam { get; set; }
    public int Realm { get; set; }
    public string? Ranged { get; set; }
    public float Range { get; set; } = 0f;
    public float Keep { get; set; } = 0f;
    public string? Summon { get; set; }
    public bool Breath { get; set; }
    // wildlife
    public string Look { get; set; } = "";        // extra body parts for quads: deer, rabbit, boar
    public bool Flee { get; set; }                // runs from the player instead of fighting
    public bool NoLoot { get; set; }              // no gold or gear, only Drops
    public bool Emissive { get; set; }            // glowing body (shadow creatures); "glow" is already a colour field on some enemies
    public Dictionary<string, int[]>? Drops { get; set; }   // materials given on death: id -> [min, max]
    // animated model (assets/models/monsters/<model>.glb): drawn instead of the built-in shapes, scaled to h metres tall, lifted by lift (fliers)
    public string Model { get; set; } = "";
    public float H { get; set; }
    public float Lift { get; set; }
    public float Size { get; set; }                 // extra scale for a model whose bounds mislead (0 = none)
    public string Tint { get; set; } = "";          // hex colour multiplied over the model (e.g. a glowing shadow fox)
    // animals (A-21, EnemyCreature.cs): proc = a procedural body from data/creatures.json (drawn instead of the .glb), neutral = only fights when struck,
    // livestock = a farm animal (ranching), fly = a bird that circles at flyAlt metres, time = "day" | "night" (only out then), sound = an Sfx id it calls with
    public string Proc { get; set; } = "";
    public bool Neutral { get; set; }
    public bool Livestock { get; set; }
    public bool Fly { get; set; }
    public float FlyAlt { get; set; } = 7f;
    public string Time { get; set; } = "";
    public string Sound { get; set; } = "";
    public float Pitch { get; set; } = 1f;
    // defenses (League of Legends style): armor reduces physical damage, mr (magic resist) reduces elemental damage, res adds per-type % resistance
    public float Armor { get; set; } = 10;
    public float Mr { get; set; } = 10;
    public Dictionary<string, float>? Res { get; set; }
    public string DmgType { get; set; } = "physical";
    public Dictionary<string, float>? OnHit { get; set; }   // status id -> chance to apply when this enemy hits the player
    // Dark Souls combat (Enemy.cs EnemyStrike.cs, data/tuning.json game.poise / game.enemyAtk; 0 = worked out from size and kind):
    // poise = how much poise damage it takes before it staggers; poiseDmg = what its blow does to the hero's poise;
    // windPause = seconds it holds the top of its wind-up (the readable telegraph); active = seconds its strike hitbox is live
    public float Poise { get; set; }
    public float PoiseDmg { get; set; }
    public float WindPause { get; set; } = -1;
    public float Active { get; set; }
    // attack kits (data/enemy_attacks.json, EnemyKit.cs): kit = the kit by name (else byType / byModel / byKind there); weapon = what it
    // holds (an armed monster model raises it and swings it: EnemyGrip)
    public string Kit { get; set; } = "";
    public string Weapon { get; set; } = "";

    /// <summary>A private copy (the definitions from EnemyDb are shared by every enemy of that type).</summary>
    public EnemyDef Clone()
    {
        var c = (EnemyDef)MemberwiseClone();
        if (Res != null) c.Res = new(Res); if (OnHit != null) c.OnHit = new(OnHit); if (Drops != null) c.Drops = new(Drops);
        return c;
    }
}

/// <summary>Loads res://data/enemies.json (extracted from the prototype). Stats are never hard-coded in C#.</summary>
public static class EnemyDb
{
    static Dictionary<string, EnemyDef>? _defs;
    /// <summary>Every enemy type (command bar: /spawn).</summary>
    public static IEnumerable<string> Types { get { Load(); return _defs!.Keys; } }
    public static bool Has(string type) { Load(); return _defs!.ContainsKey(type); }

    public static EnemyDef Get(string type)
    {
        Load();
        return _defs!.TryGetValue(type, out var d) ? d : new EnemyDef();
    }

    /// <summary>
    /// 2026-12-04 faster monsters (data/tuning.json): every monster's speed x game.monsters.speedMul (not livestock or animals that only flee),
    /// its wind-up ("wind" and its own "windPause") x game.enemyAtk.windMul, its cooldown ("cd": recovery and the pause before the next
    /// blow) x game.enemyAtk.cdMul. All 1 = the numbers in data/enemies.json as written.
    /// </summary>
    static void Quicken(EnemyDef d)
    {
        if (!d.Livestock && !d.Flee) d.Spd *= Tune.F("monsters.speedMul", 1f);
        float w = Tune.F("enemyAtk.windMul", 1f); d.Wind *= w; if (d.WindPause >= 0) d.WindPause *= w;
        d.Cd *= Tune.F("enemyAtk.cdMul", 1f);
    }
    /// <summary>Dev menu / World Lab: read data/enemies.json again on the next use (new spawns and remade bodies use it).</summary>
    public static void Reset() { _defs = null; KitDb.Reset(); }
    static void Load()
    {
        if (_defs != null) return;
        _defs = new Dictionary<string, EnemyDef>();
        try
        {
            using var doc = JsonUtil.Load("res://data/enemies.json");   // through JsonUtil so data/tuning.json can override monster stats
            var opt = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            foreach (var p in doc.RootElement.GetProperty("enemies").EnumerateObject())
            {
                if (p.Name.StartsWith("_")) continue;   // notes
                try { var def = JsonSerializer.Deserialize<EnemyDef>(p.Value.GetRawText(), opt) ?? new EnemyDef(); if (def.Proc != "" && def.Model == "") def.Model = "proc:" + def.Proc; Quicken(def); _defs[p.Name] = def; }   // a procedural animal counts as a model (its height is "h")
                catch (Exception e) { GD.PushError($"enemy '{p.Name}': {e.Message}"); }
            }
        }
        catch (Exception e) { GD.PushError("enemies.json: " + e.Message); }
    }
}
