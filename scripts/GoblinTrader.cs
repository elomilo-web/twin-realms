using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Goblin traders underground (2026-12-06; data/blocks_mining.json "goblinTrader"): while our hero is a few metres under the land (in a
/// cave or a mineshaft, SkyLife.HeroUnder), now and then a friendly goblin with a lantern turns up beside them. E opens a small shop in
/// yes/no steps (Ui.Ask): a few deals picked for the visit from torches, ores, food, potions and the next pickaxe tier (ToolDb), then the
/// general wares (Ui.OpenShop). Each deal sells once per goblin, then the next is offered; with all sold it says goodbye and leaves.
/// It leaves after "stay" seconds, or when the hero walks off or climbs out. Its body is a real (neutral) monster, goblinTrader: it can be
/// attacked, and killing it calls the Goblin King (GoblinKing.cs). Local to our own game.
/// Dev: "/goblin" calls one now.
/// </summary>
public partial class GoblinTrader : Node3D, IInteractable
{
    sealed class Offer { public string Mat = "", Pot = ""; public int N = 1, Price = 10; public bool Pick; public float Markup = 1f; }
    static readonly List<Offer> _offers = new();
    static string[] _names = { "Snikk" }, _greet = { "Psst! Miner! Gobbo has goods." }, _bye = { "Off into the dark I go!" };
    static float _everyLo = 45, _everyHi = 90, _chance = .35f, _minDepth = 4, _stay = 150, _leaveDist = 36, _cooldown = 240, _distLo = 3, _distHi = 6; static int _deals = 4;
    static bool _loaded, _reg; static float _next = 30f; static GoblinTrader? _cur;

    public string TraderName = "Snikk"; float _life, _awayT; readonly List<Offer> _mine = new(); int _idx; Enemy? _body; string _line = ""; bool _done;
    public string Prompt => $"Trade with {TraderName} the goblin";
    public bool CanInteract => _life < _stay && !_done && (_body == null || IsInstanceValid(_body) && !_body.Dead && !_body.Hunting);

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        var r = CaveGen.Root; if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("goblinTrader", out var g) || g.ValueKind != JsonValueKind.Object) return;
        static string[] S(JsonElement e, string k, string[] d) { if (!e.TryGetProperty(k, out var a) || a.ValueKind != JsonValueKind.Array) return d; var l = new List<string>(); foreach (var x in a.EnumerateArray()) l.Add(x.GetString() ?? ""); return l.Count > 0 ? l.ToArray() : d; }
        if (g.TryGetProperty("every", out var ev) && ev.ValueKind == JsonValueKind.Array && ev.GetArrayLength() >= 2) { _everyLo = ev[0].GetSingle(); _everyHi = Math.Max(_everyLo, ev[1].GetSingle()); }
        if (g.TryGetProperty("spawnDist", out var sd) && sd.ValueKind == JsonValueKind.Array && sd.GetArrayLength() >= 2) { _distLo = sd[0].GetSingle(); _distHi = Math.Max(_distLo, sd[1].GetSingle()); }
        _chance = JsonUtil.F(g, "chance", _chance); _minDepth = JsonUtil.F(g, "minDepth", _minDepth); _stay = JsonUtil.F(g, "stay", _stay); _leaveDist = JsonUtil.F(g, "leaveDist", _leaveDist);
        _cooldown = JsonUtil.F(g, "cooldown", _cooldown); _deals = Math.Max(1, (int)JsonUtil.F(g, "dealsPerVisit", _deals));
        _names = S(g, "names", _names); _greet = S(g, "greet", _greet); _bye = S(g, "bye", _bye);
        if (g.TryGetProperty("offers", out var os) && os.ValueKind == JsonValueKind.Array)
            foreach (var o in os.EnumerateArray())
            {
                if (o.ValueKind != JsonValueKind.Object) continue;
                var of = new Offer { Mat = JsonUtil.S(o, "mat", ""), Pot = JsonUtil.S(o, "pot", ""), N = Math.Max(1, (int)JsonUtil.F(o, "n", 1)), Price = Math.Max(1, (int)JsonUtil.F(o, "price", 10)), Markup = JsonUtil.F(o, "markup", 1f) };
                of.Pick = o.TryGetProperty("pick", out var pk) && pk.ValueKind == JsonValueKind.True;
                _offers.Add(of);
            }
        _next = _everyLo * .5f;
    }

    public static void Register()
    {
        if (_reg) return; _reg = true;
        Commands.Register("goblin", "Calls a goblin trader beside you now (normally only underground: data/blocks_mining.json goblinTrader)", a =>
        {
            Load(); if (Player.Instance is not { } p) return "no hero";
            return Spawn(p.GlobalPosition, true) ? $"{_cur!.TraderName} the goblin trader is here" : "no room for a goblin here";
        });
    }

    /// <summary>SkyLife's check (every few seconds): maybe a goblin turns up while the hero is under the land.</summary>
    public static void Check(float step, Vector3 hero)
    {
        Load(); if (_offers.Count == 0) return;
        if (_cur != null && IsInstanceValid(_cur)) return;
        _next -= step; if (_next > 0) return;
        _next = _everyLo + GD.Randf() * (_everyHi - _everyLo);
        if (!SkyLife.HeroUnder || SkyLife.HeroDepth < _minDepth || GD.Randf() > _chance) return;
        if (Spawn(hero, false)) _next = Math.Max(_next, _cooldown);
    }
    /// <summary>Per frame (SkyLife): nothing to do unless a goblin is out.</summary>
    public static void Tick(float dt) => GoblinKing.CrownTick(dt);

    static bool Spawn(Vector3 hero, bool any)
    {
        if (World.I is not { } w || Net.Dedicated) return false;
        if (_cur != null && IsInstanceValid(_cur)) _cur.QueueFree();
        for (int t = 0; t < 16; t++)
        {
            float a = GD.Randf() * Mathf.Tau, d = _distLo + GD.Randf() * (_distHi - _distLo);
            var c = Blocks.Cell(hero + new Vector3(Mathf.Cos(a) * d, 0, Mathf.Sin(a) * d));
            for (int dy = 1; dy >= -2; dy--)
            {
                int y = c.Y + dy;
                byte f = BlockWorld.At(Blocks.Centre(c.X, y - 1, c.Z)), b0 = BlockWorld.At(Blocks.Centre(c.X, y, c.Z)), b1 = BlockWorld.At(Blocks.Centre(c.X, y + 1, c.Z));
                if (b0 != 0 || b1 != 0 || f == 0 || f == 255 || !Blocks.Def(f).Solid || Blocks.Def(f).IsFluid) continue;
                var g = new GoblinTrader { TraderName = _names[(int)(GD.Randi() % (uint)_names.Length)], Position = Blocks.W(c.X + .5f, y, c.Z + .5f) };
                w.Over.AddChild(g); _cur = g;
                Fx.Dust(g.GlobalPosition, .8f); Sfx.Play("coin", .6f, 1.3f);
                Ui.Note($"A goblin trader scurries out of the dark: {g.TraderName}", new Color(.6f, .95f, .5f));
                return true;
            }
        }
        return false;
    }

    public override void _Ready()
    {
        AddToGroup("interact");
        // the visit's deals: a few of the offers (the pick upgrade only when there is a better pick to sell)
        var pool = new List<Offer>(_offers); int want = Math.Min(_deals, pool.Count);
        while (_mine.Count < want && pool.Count > 0) { int i = (int)(GD.Randi() % (uint)pool.Count); var o = pool[i]; pool.RemoveAt(i); if (o.Pick && PickTier() <= 0) continue; _mine.Add(o); }
        _line = _greet[(int)(GD.Randi() % (uint)_greet.Length)];
        // the body: a neutral monster (it only fights back when struck) that can be killed; this node follows it and holds the shop
        if (EnemyDb.Has("goblinTrader") && GetParent() is Node par)
        {
            _body = new Enemy { Type = "goblinTrader", Level = Math.Max(1, Game.D.Level), Ambusher = true, NoLeash = true, AnyRealm = true, RespawnTime = 0, Prefix = TraderName + " the ", Position = Position };
            par.CallDeferred(Node.MethodName.AddChild, _body);
        }
        else
        {
            try { _body = Enemy.MakeBody("goblin", Math.Max(1, Game.D.Level)); AddChild(_body); } catch (Exception e) { GD.PushWarning("[GOBLIN] body: " + e.Message); }
            AddChild(new Label3D { Text = TraderName + "\n<goblin trader>", Position = new Vector3(0, 2.1f, 0), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, FontSize = 40, PixelSize = .006f, Modulate = new Color(.7f, 1f, .55f), OutlineSize = 8, NoDepthTest = false });
        }
        AddChild(new OmniLight3D { Position = new Vector3(.4f, 1.2f, .3f), LightColor = new Color(1f, .75f, .4f), OmniRange = 7f, LightEnergy = 1.4f, ShadowEnabled = false });
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta; _life += dt;
        var p = Player.Instance;
        bool own = _body != null && _body.Type == "goblinTrader";
        if (own && (!IsInstanceValid(_body) || _body!.Dead))
        {   // killed: the Goblin King comes for the gold
            var at = IsInstanceValid(_body) ? _body!.GlobalPosition : GlobalPosition;
            Ui.Note($"{TraderName} squeals as he falls... something answers from the dark!", new Color(1f, .7f, .3f));
            GoblinKing.Summon(at);
            if (_cur == this) _cur = null; QueueFree(); return;
        }
        if (own && _body!.IsInsideTree()) GlobalPosition = _body.GlobalPosition;   // the shop stays with the body
        if (p != null)
        {
            var to = p.GlobalPosition - GlobalPosition; to.Y = 0;
            if (!own && to.LengthSquared() > .01f) Rotation = new Vector3(0, Mathf.LerpAngle(Rotation.Y, Mathf.Atan2(to.X, to.Z), 1f - Mathf.Exp(-4f * dt)), 0);
            bool away = to.Length() > _leaveDist || !SkyLife.HeroUnder || Dungeon.Active; _awayT = away ? _awayT + dt : 0;
        }
        if ((_life > _stay || _awayT > 8f || p == null) && !(own && _body!.Hunting && _awayT < 30f))   // a fight keeps it here (until the hero runs off)
        {
            if (p != null && GlobalPosition.DistanceTo(p.GlobalPosition) < 30f) Ui.Note($"{TraderName}: \"{_bye[(int)(GD.Randi() % (uint)_bye.Length)]}\"", Ui.Dim);
            Fx.Dust(GlobalPosition, .8f); if (_cur == this) _cur = null;
            if (own && IsInstanceValid(_body)) _body!.QueueFree();
            QueueFree();
        }
    }

    public override void _ExitTree() { if (_body != null && IsInstanceValid(_body) && _body.Type == "goblinTrader" && !_body.Dead && !_body.IsQueuedForDeletion()) _body.QueueFree(); }   // (a /goblin call or a reload: the body goes with the shop)

    static int PickTier()
    {
        int have = ToolDb.Best(Game.D, "pickaxe")?.Tier ?? 0, next = have + 1;
        return next <= ToolDb.Tiers("pickaxe") ? next : 0;
    }
    (string what, int price) Describe(Offer o)
    {
        if (o.Pick) { int t = PickTier(); return t <= 0 ? ("", 0) : (ToolDb.Name("pickaxe", t), Math.Max(1, Mathf.RoundToInt(ToolDb.Price("pickaxe", t) * o.Markup))); }
        if (o.Pot != "") return ($"{o.N} {(o.Pot == "mp" ? "mana" : "health")} potion{(o.N > 1 ? "s" : "")}", o.Price);
        return ($"{o.N} {GatherDb.Mat(o.Mat).Name}", o.Price);
    }

    public void Interact()
    {
        if (Ui.I == null) return; _life = Mathf.Min(_life, _stay - 20f);   // trading keeps it a little longer
        Sfx.Play("click"); Show(0);
    }
    void Show(int i)
    {
        if (Ui.I == null || !IsInstanceValid(this)) return;
        while (i < _mine.Count && Describe(_mine[i]).what == "") i++;
        _idx = i; var d = Game.D;
        if (_mine.Count == 0)
        {   // every deal bought: goodbye, and off it goes
            _done = true; _life = Mathf.Max(_life, _stay - 3f);
            Ui.I.Ask($"{TraderName}: \"All sold! Gobbo's pack is empty. {_bye[(int)(GD.Randi() % (uint)_bye.Length)]}\"", "Goodbye", "Close", _ => { });
            return;
        }
        if (i >= _mine.Count)
        {
            Ui.I.Ask($"{TraderName}: \"That's all Gobbo carries in the pack. Want a look at the other stuff?\"", "Browse wares", "Goodbye", b => { if (b) Ui.I?.OpenShop("buy"); });
            return;
        }
        var (what, price) = Describe(_mine[i]);
        Ui.I.Ask($"{TraderName}: \"{_line}\"\n\nDeal {i + 1} of {_mine.Count}: {what} for {price} gold.   (you have {d.Gold} gold)", "Buy", "Next deal", yes =>
        {
            if (!yes) { Show(_idx + 1); return; }
            if (!Buy(_mine[_idx], price)) { Show(_idx + 1); return; }
            _mine.RemoveAt(_idx);   // each deal sells once per goblin: the next offer takes its place
            Show(_idx < _mine.Count ? _idx : 0);
        });
    }
    bool Buy(Offer o, int price)
    {
        var d = Game.D;
        if (d.Gold < price) { Sfx.UiError(); Ui.Note("Not enough gold", new Color(1, .5f, .5f)); return false; }
        d.Gold -= price; Sfx.Play("coin");
        var at = GlobalPosition;
        if (o.Pick) { int t = PickTier(); if (t <= 0) { d.Gold += price; return false; } var it = ToolDb.Give(d, "pickaxe", t); ToolDb.ToBar(it); Ui.Note($"You bought {it.Name}", Ui.Gold); }
        else if (o.Pot == "hp") { d.HpPot += o.N; Ui.Note($"+{o.N} health potion{(o.N > 1 ? "s" : "")}", Ui.Gold); }
        else if (o.Pot == "mp") { d.MpPot += o.N; Ui.Note($"+{o.N} mana potion{(o.N > 1 ? "s" : "")}", Ui.Gold); }
        else GatherDb.Give(o.Mat, o.N, at);
        _line = "Pleasure! Pleasure!"; Game.Save();
        return true;
    }
}
