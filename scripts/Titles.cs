using System.Collections.Generic;
using Godot;

namespace TwinRealms;

/// <summary>
/// Titles: earned names a hero can wear (Character menu). The worn title shows beside the name on the HUD and over the hero for friends,
/// adds its stats to the stat table, may leave a trail, and may carry a passive. Felled Angel (for beating Scarletta): +15% movement
/// speed and a trail of fading white angel feathers while moving. The raid bosses of data/raids.json each give one more, with a
/// passive (PlayerRaidPerks.cs runs them): Tidebreaker (Undertow), Sunblessed (Noonfire), Ashen Conqueror (Cinderheart),
/// Winterborn (Rime Touch), Wildheart (Evergreen).
/// </summary>
public static class Titles
{
    public const string FelledAngel = "felledAngel";
    public sealed class Def
    {
        public string Id = "", Name = "", Desc = "", Passive = "", PassiveName = "", PassiveText = ""; public Dictionary<string, float> Mods = new(); public bool Feathers;
        /// <summary>The trail's colour (Felled Angel: white feathers; raid titles: motes in the boss's glow).</summary>
        public Color Trail = new(1f, 1f, .98f);
        public bool HasTrail => Feathers || Passive != "";
    }
    static Dictionary<string, Def>? _all;
    static Dictionary<string, Def> AllMap
    {
        get
        {
            if (_all != null) return _all;
            _all = new() { [FelledAngel] = new Def { Id = FelledAngel, Name = "Felled Angel", Desc = "Earned by defeating Scarletta, The Rotting Blade.", Mods = new() { ["move"] = 15 }, Feathers = true } };
            foreach (var r in Raids.All)
                if (r.TitleId != "") _all[r.TitleId] = new Def { Id = r.TitleId, Name = r.TitleName, Desc = $"Earned by defeating {r.Name}.", Mods = new(r.TitleMods), Passive = r.Passive, PassiveName = r.PassiveName, PassiveText = r.PassiveText, Trail = r.Glow };
            return _all;
        }
    }
    public static Def? Get(string? id) => id != null && AllMap.TryGetValue(id, out var d) ? d : null;
    public static IEnumerable<Def> All => AllMap.Values;
    /// <summary>The worn title's passive id ("" = none).</summary>
    public static string Passive => Get(Game.D.Title)?.Passive ?? "";

    /// <summary>Gives our hero a title; false when they already had it.</summary>
    public static bool Grant(string id) { var d = Game.D; if (d.Titles.Contains(id) || Get(id) == null) return false; d.Titles.Add(id); Game.Notify(); return true; }
    /// <summary>Wears a title ("" = none).</summary>
    public static void Wear(string id) { var d = Game.D; d.Title = id == "" || d.Titles.Contains(id) ? id : ""; Game.Notify(); Game.Save(); }
    /// <summary>The worn title's stats (Game.RecalcTree).</summary>
    public static void Apply(PlayerStats d, TreeStats ts) { if (Get(d.Title) is { } t) foreach (var kv in t.Mods) ts[kv.Key] += kv.Value; }
    /// <summary>Name with the title, for name bars and tags.</summary>
    public static string WithTitle(string name, string? title) => Get(title) is { } t ? $"{name}, {t.Name}" : name;
    /// <summary>One line for the title picker: stats, then the passive's name.</summary>
    public static string Summary(Def t)
    {
        var parts = new List<string>(); foreach (var kv in t.Mods) parts.Add(TreeDb.StatText(kv.Key, kv.Value));
        if (t.Feathers) parts.Add("feather trail"); if (t.PassiveName != "") parts.Add(t.PassiveName);
        return parts.Count > 0 ? "  (" + string.Join(", ", parts) + ")" : "";
    }

    // ---------------------------------------------------------------- the raid titles' passives (our hero's side; hooks in Enemy and Player)
    /// <summary>Our hero struck a monster: Noonfire (a critical hit burns), Rime Touch (15% to chill).</summary>
    public static void OnHeroHit(Enemy e, HitInfo h)
    {
        switch (Passive)
        {
            case "noonfire": if (h.Crit) h.With("burn", 1f); break;
            case "rime": if (GD.Randf() < Tune.F("raid.rimeChance", .15f)) h.With("chill", 1f); break;
        }
    }
    /// <summary>Our hero slew a monster: Cinderheart (it bursts into flame, burning everything within 6 m).</summary>
    public static void OnKill(Enemy dead)
    {
        if (Passive != "cinderheart" || Player.Instance is not { } p || !GodotObject.IsInstanceValid(dead)) return;
        var at = dead.GlobalPosition; float r = Tune.F("raid.cinderRadius", 6f), dmg = Game.D.WpnDmg() * Tune.F("raid.cinderDamage", .4f);
        Vfx.Flash(at + Vector3.Up, new Color(1f, .5f, .2f), 4f, 12f, .3f); Vfx.Ring(at + Vector3.Up * .1f, r, new Color(1f, .5f, .2f), .4f); Fx.Burst(at + Vector3.Up, new Color(1f, .55f, .2f), 24, 6f, .6f, .14f);
        foreach (var n in p.GetTree().GetNodesInGroup("enemies"))
            if (n is Enemy e && e != dead && !e.Dead && e.GlobalPosition.DistanceTo(at) < r)
                e.TakeHit(new HitInfo { Damage = dmg, Type = "fire", From = at, IsPlayer = true, Attacker = p, Fire = true }.With("burn", 1f));
    }
}

/// <summary>The trail behind a hero wearing a trail title (ours and friends'): white angel feathers (Felled Angel) or glowing motes.</summary>
public static class FeatherTrail
{
    static readonly Dictionary<Color, Material> _mats = new(); static QuadMesh? _mesh, _mote;
    /// <summary>Call every frame with the hero's position and ground speed; drops a feather every so often while moving.</summary>
    public static void Tick(ref float timer, Vector3 at, float speed, float dt) => Tick(ref timer, at, speed, dt, Titles.Get(Titles.FelledAngel)!);
    public static void Tick(ref float timer, Vector3 at, float speed, float dt, Titles.Def t)
    {
        if (speed < 1f || Game.Root == null) { timer = 0; return; }
        timer -= dt; if (timer > 0) return; timer = t.Feathers ? .07f : .12f;
        if (!_mats.TryGetValue(t.Trail, out var mat))
            _mats[t.Trail] = mat = new StandardMaterial3D { AlbedoColor = new Color(t.Trail, .95f), EmissionEnabled = true, Emission = t.Trail, EmissionEnergyMultiplier = t.Feathers ? .6f : 1.6f, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        _mesh ??= new QuadMesh { Size = new Vector2(.09f, .3f) }; _mote ??= new QuadMesh { Size = new Vector2(.12f, .12f) };
        var f = new MeshInstance3D { Mesh = t.Feathers ? _mesh : _mote, MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        Game.Root.AddChild(f);
        f.GlobalPosition = at + new Vector3((GD.Randf() - .5f) * .6f, .6f + GD.Randf() * 1.1f, (GD.Randf() - .5f) * .6f);
        f.Rotation = new Vector3(GD.Randf() * Mathf.Tau, GD.Randf() * Mathf.Tau, GD.Randf() * Mathf.Tau);
        float life = 1.3f + GD.Randf() * .6f; var drift = t.Feathers ? new Vector3((GD.Randf() - .5f) * 1.2f, -.9f - GD.Randf() * .6f, (GD.Randf() - .5f) * 1.2f) : new Vector3((GD.Randf() - .5f) * .8f, .5f + GD.Randf() * .6f, (GD.Randf() - .5f) * .8f);
        var tw = f.CreateTween().SetParallel(true);
        tw.TweenProperty(f, "global_position", f.GlobalPosition + drift, life).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
        tw.TweenProperty(f, "rotation", f.Rotation + new Vector3(GD.Randf() * 3f, GD.Randf() * 4f, GD.Randf() * 3f), life);
        tw.TweenProperty(f, "transparency", 1f, life * .7f).SetDelay(life * .3f);   // the shared trail material; the feather fades (was a copy per feather)
        tw.Chain().TweenCallback(Callable.From(f.QueueFree));
    }
}
