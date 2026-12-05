using Godot;

namespace TwinRealms;

/// <summary>
/// The hero's side of the raid rewards (data/raids.json): the worn title's passive (Titles.cs) and the worn wings' ability (Wings.cs).
///  Titles: Undertow (Tidebreaker: once every 45 s, a blow that would drop us below 30% raises a water shield of 25% health),
///  Evergreen (Wildheart: every 8 s, when hurt, mend 4% health). Noonfire, Rime Touch and Cinderheart ride on our blows and kills
///  (Titles.OnHeroHit / OnKill, called from Enemy).
///  Wings: Mireveil (Veiled: ordinary monsters lose sight of us in flight, Enemy.cs), Cinderwings (embers burn the monsters below),
///  Rimefeather (diving into the ground bursts into a frost nova), Bloomwings (heal while flying). Sunscale's speed and every pair's
///  stamina drain are in FlyMove (Wings.SpeedMul / DrainMul).
/// </summary>
public partial class Player
{
    float _undertowReady, _evergreenT, _emberT, _diveT, _novaReady; bool _wasFlying;
    /// <summary>Mireveil Wings: flying, we are hidden from ordinary monsters.</summary>
    public bool Veiled => Flying && !Mounted && Wings.Kind == "mireveil";

    void RaidPerksTick(float dt)
    {
        if (Dead) { _wasFlying = false; return; }
        var D = Game.D;
        // ---- title passives
        if (Titles.Passive == "evergreen")
        {
            _evergreenT -= dt;
            if (_evergreenT <= 0 && Hp < D.MaxHp())
            {
                _evergreenT = Tune.F("raid.evergreenEvery", 8f); float a = D.MaxHp() * Tune.F("raid.evergreenHeal", .04f) * HealIn; Hp = Mathf.Min(D.MaxHp(), Hp + a);
                FloatText.Spawn(this, GlobalPosition + new Vector3(0, 2.2f, 0), "+" + Mathf.RoundToInt(a), new Color(.6f, 1f, .45f), .8f);
                Fx.Burst(GlobalPosition + Vector3.Up, new Color(.6f, 1f, .4f), 10, 2.5f, .7f, .1f, 1f);
            }
        }
        // ---- wing abilities
        string wk = Wings.Worn ? Wings.Kind : "";
        bool flying = Flying && !Mounted;
        if (flying && wk == "bloomwing") Hp = Mathf.Min(D.MaxHp(), Hp + D.MaxHp() * Tune.F("raid.bloomwingHeal", .015f) * HealIn * dt);
        if (flying && wk == "cinderwing")
        {
            _emberT -= dt;
            if (_emberT <= 0)
            {
                _emberT = .45f; float r = Tune.F("raid.emberRadius", 6f), dmg = D.WpnDmg() * Tune.F("raid.emberDamage", .25f);
                Fx.Burst(GlobalPosition + Vector3.Up * .5f, new Color(1f, .5f, .15f), 8, 2f, .9f, .12f, -8f);
                foreach (var n in GetTree().GetNodesInGroup("enemies"))
                    if (n is Enemy e && !e.Dead && e.GlobalPosition.Y < GlobalPosition.Y + .5f && new Vector2(e.GlobalPosition.X - GlobalPosition.X, e.GlobalPosition.Z - GlobalPosition.Z).Length() < r && GlobalPosition.Y - e.GlobalPosition.Y < 30f)
                        e.TakeHit(new HitInfo { Damage = dmg, Type = "fire", From = GlobalPosition, IsPlayer = true, Attacker = this, Fire = true, NoText = false }.With("burn", .5f));
            }
        }
        if (wk == "rimefeather")
        {
            // Glacial Dive: diving (Roll held in flight) into the ground bursts into a frost nova
            if (flying && Input.IsActionPressed(Inputs.Roll) && Velocity.Y < -4f) _diveT = .5f; else _diveT -= dt;
            if (_wasFlying && IsOnFloor() && _diveT > 0 && Game.PlayTime >= _novaReady)
            {
                _novaReady = Game.PlayTime + Tune.F("raid.novaCooldown", 4f); float r = Tune.F("raid.novaRadius", 7f), dmg = D.WpnDmg() * Tune.F("raid.novaDamage", 1.2f);
                Vfx.FrostNova(GlobalPosition, r); Rig?.Shake(.25f); Sfx.Play("zap", .5f);
                foreach (var n in GetTree().GetNodesInGroup("enemies"))
                    if (n is Enemy e && !e.Dead && e.GlobalPosition.DistanceTo(GlobalPosition) < r)
                        e.TakeHit(new HitInfo { Damage = dmg, Type = "frost", From = GlobalPosition, IsPlayer = true, Attacker = this, Knock = 4f }.With("chill", 1f));
                _diveT = 0;
            }
        }
        _wasFlying = flying || (_wasFlying && !IsOnFloor());   // still "from the air" until we touch down
    }

    /// <summary>Tidebreaker's Undertow: before a blow that would drop us below 30% health, once every 45 s, a water shield (25% health) rises.</summary>
    void UndertowCheck(float dmg)
    {
        if (Titles.Passive != "undertow" || Game.PlayTime < _undertowReady || dmg <= 0) return;
        var D = Game.D; if (Hp - dmg >= D.MaxHp() * Tune.F("raid.undertowAt", .3f)) return;
        _undertowReady = Game.PlayTime + Tune.F("raid.undertowCooldown", 45f);
        Ward = Mathf.Max(Ward, D.MaxHp() * Tune.F("raid.undertowShield", .25f)); WardT = Mathf.Max(WardT, 6f); ShowWard();
        Ui.Note("Undertow: the water rises to shield you", new Color(.5f, .95f, 1f)); Fx.Ring(GlobalPosition, 3f, new Color(.4f, .9f, 1f), .5f);
    }
}
