using System;
using Godot;

namespace TwinRealms;

/// <summary>
/// The smithing minigame (2026-12-06, the owner: "smithing into a minigame and depending on results of minigame the rate of success and
/// tier go up"). Three steps at the anvil:
///  1. Heat: hold (left mouse, Space or pad A) to work the bellows; keep the needle in the hot zone (6 s).
///  2. Hammer: five strikes; a ring closes on the target ring: strike (press) when they meet.
///  3. Quench: the glow cools; press once while the marker is in the quench zone.
/// Score 0-100 (heat 35%, hammer 45%, quench 20%) -> success chance (40% + 0.6 x score) and quality tier (Crude, Common, Fine, Masterwork,
/// Legendary: stat multiplier, Masterwork and Legendary also raise the rarity one step). Each smithing level widens the zones 2% (up to
/// +60%). Auto-forge skips the game with a capped score (at most 55). The dev path (DevAuto, the autoplay bot) finishes at once.
/// </summary>
public static class SmithGame
{
    public static readonly string[] QualityNames = { "Crude", "Common", "Fine", "Masterwork", "Legendary" };
    static readonly float[] QualityMul = { .85f, 1f, 1.1f, 1.22f, 1.4f };
    /// <summary>For the autoplay bot: every smithing minigame finishes at once with DevScore (a success).</summary>
    public static bool DevAuto; public static int DevScore = 75;
    public static int Quality(int score) => score < 30 ? 0 : score < 55 ? 1 : score < 75 ? 2 : score < 90 ? 3 : 4;
    public static float Chance(int score) => Mathf.Clamp(.4f + .006f * score, 0, 1);
    public static float Widen => Mathf.Min(1.6f, 1f + .02f * Math.Max(LifeSkills.SmithLevel(false), LifeSkills.SmithLevel(true)));
    /// <summary>The auto-forge score: from the smithing level, a little luck, never above 55.</summary>
    public static int AutoScore() => Math.Clamp(28 + LifeSkills.Level(Game.D, "smithing") + (int)(GD.Randi() % 11) - 5, 5, 55);
    public static int SmithLevel => LifeSkills.Level(Game.D, "smithing");

    /// <summary>Quality on a new or reworked piece: base stats times the tier's factor; Masterwork and Legendary one rarity up; the name
    /// gets the tier's word (Common: none).</summary>
    public static void Apply(Item it, int quality, bool rename = true)
    {
        // weaponsmithing / armorsmithing milestones add their quality bonus on top of the tier (LifeSkills.SmithQuality, capped 40%)
        bool armor = it.Def > 0 && it.Dmg <= 0;
        quality = Math.Clamp(quality, 0, 4); float k = QualityMul[quality] * (1f + LifeSkills.SmithQuality(armor));
        int M(int x) => x <= 0 ? x : Math.Max(1, Mathf.RoundToInt(x * k));
        it.Dmg = M(it.Dmg); it.Def = M(it.Def); it.Hp = M(it.Hp); it.Mp = M(it.Mp); if (it.Sp > 0) it.Sp = (float)Math.Round(it.Sp * k, 3);
        if (quality >= 3) it.Rar = Math.Min(4, it.Rar + 1);
        if (!rename) return;
        string bare = StripQuality(it.Name);
        it.Name = quality == 1 ? bare : QualityNames[quality] + " " + bare;
    }
    public static string StripQuality(string n) { foreach (var q in QualityNames) if (n.StartsWith(q + " ")) return n[(q.Length + 1)..]; return n; }

    /// <summary>
    /// Runs the minigame in its own window, then calls done(score, success, quality). Closing the window (Esc) calls nothing: nothing is
    /// paid. back: reopens the window the game came from after the result.
    /// </summary>
    public static void Run(string what, Action<int, bool, int> done)
    {
        if (DevAuto) { int s = DevScore; done(s, true, Quality(s)); return; }
        Ui.I?.OpenSmithGame(what, done);
    }
    /// <summary>The roll: success by the score's chance (always at 100).</summary>
    public static bool Roll(int score) => score >= 100 || GD.Randf() < Chance(score);
}

/// <summary>The minigame's playfield (drawn; reads its own input while visible).</summary>
public partial class SmithGameCtl : Control
{
    public Action<int>? Finished;
    int _phase; float _t, _heat = .3f, _inZone, _ring = 1f, _quench = 1f; int _strike; float _hammerSum; bool _held, _done; int _score;
    float _hz, _hw, _tol, _qz, _qw; string _msg = "";
    const float HeatTime = 6f, Beat = 1.1f, QuenchTime = 2.2f; const int Strikes = 5;
    float _heatScore, _quenchScore = -1;

    public override void _Ready()
    {
        FocusMode = FocusModeEnum.All; MouseFilter = MouseFilterEnum.Stop;
        float w = SmithGame.Widen; _hz = .62f + GD.Randf() * .16f; _hw = .07f * w; _tol = .055f * w; _qz = .28f + GD.Randf() * .2f; _qw = .07f * w;
        _msg = "HEAT: hold to work the bellows, keep the needle in the glowing zone";
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb) { Press(mb.Pressed); AcceptEvent(); }
    }
    public override void _Input(InputEvent e)
    {
        if (!IsVisibleInTree() || _done) return;
        if (e is InputEventKey { Keycode: Key.Space, Echo: false } k) { Press(k.Pressed); GetViewport().SetInputAsHandled(); }
        else if (e is InputEventJoypadButton { ButtonIndex: JoyButton.A } jb) { Press(jb.Pressed); GetViewport().SetInputAsHandled(); }
    }
    void Press(bool down)
    {
        bool edge = down && !_held; _held = down; if (!edge || _done) return;
        if (_phase == 1) Strike();
        else if (_phase == 2) Quench();
    }
    void Strike()
    {
        float err = Mathf.Abs(_ring - .3f); float s = Mathf.Clamp(1f - err / (_tol * 3f), 0, 1) * 100f;
        _hammerSum += s; Sfx.Play("hit", .8f, .9f + s / 500f); _msg = s > 80 ? "Clean strike!" : s > 40 ? "Good strike" : "Glancing blow";
        NextStrike();
    }
    void NextStrike() { _strike++; _ring = 1f; if (_strike >= Strikes) { _phase = 2; _t = 0; _msg = "QUENCH: press when the marker is in the blue zone"; } }
    void Quench()
    {
        float err = Mathf.Max(0, Mathf.Abs(_quench - _qz) - _qw); _quenchScore = Mathf.Clamp(1f - err / .15f, 0, 1) * 100f;
        Sfx.Play("pickup", .7f); Finish();
    }
    void Finish()
    {
        if (_done) return; _done = true; if (_quenchScore < 0) _quenchScore = 0;
        float hammer = _hammerSum / Strikes;
        _score = Mathf.RoundToInt(_heatScore * .35f + hammer * .45f + _quenchScore * .2f);
        _msg = $"Heat {_heatScore:0}   Hammer {hammer:0}   Quench {_quenchScore:0}"; QueueRedraw();
        Finished?.Invoke(_score);
    }

    public override void _Process(double delta)
    {
        if (_done || !IsVisibleInTree()) return; float dt = (float)delta; _t += dt;
        if (_phase == 0)
        {
            _heat += (_held ? .55f : -.42f) * dt + (GD.Randf() - .5f) * .05f * dt * 10f; _heat = Mathf.Clamp(_heat, 0, 1);
            if (Mathf.Abs(_heat - _hz) <= _hw) _inZone += dt;
            _heatScore = Mathf.Clamp(_inZone / HeatTime * 125f, 0, 100);
            if (_t >= HeatTime) { _phase = 1; _t = 0; _ring = 1f; _msg = "HAMMER: strike when the closing ring meets the gold ring"; }
        }
        else if (_phase == 1)
        {
            _ring -= dt / Beat; if (_ring <= 0) { _msg = "Missed the beat"; NextStrike(); }
        }
        else if (_phase == 2)
        {
            _quench = 1f - _t / QuenchTime; if (_quench <= 0) { _quenchScore = 0; Finish(); }
        }
        QueueRedraw();
    }

    public override void _Draw()
    {
        var F = ThemeDB.FallbackFont; var sz = Size; DrawRect(new Rect2(Vector2.Zero, sz), new Color(.06f, .05f, .045f, .95f));
        string[] steps = { "1 Heat", "2 Hammer", "3 Quench" };
        for (int i = 0; i < 3; i++) DrawString(F, new Vector2(20 + i * 130, 26), steps[i], HorizontalAlignment.Left, -1, 16, i == _phase && !_done ? new Color("ffd24a") : i < _phase || _done ? new Color(.6f, .9f, .6f) : new Color(.6f, .6f, .6f));
        DrawString(F, new Vector2(20, sz.Y - 16), _msg, HorizontalAlignment.Left, sz.X - 40, 15, Colors.White);
        var c = new Vector2(sz.X * .5f, sz.Y * .52f);
        if (_done)
        {
            DrawString(F, c + new Vector2(-200, -10), $"Score {_score}", HorizontalAlignment.Center, 400, 34, new Color("ffd24a"));
            DrawString(F, c + new Vector2(-200, 28), $"{SmithGame.QualityNames[SmithGame.Quality(_score)]}   ·   {SmithGame.Chance(_score) * 100:0}% success", HorizontalAlignment.Center, 400, 18, Colors.White);
            return;
        }
        if (_phase == 0)
        {   // a vertical gauge: the hot zone glows, the needle is the heat
            var r = new Rect2(c.X - 30, 50, 60, sz.Y - 110); DrawRect(r, new Color(.15f, .1f, .08f));
            float y0 = r.End.Y - (_hz + _hw) * r.Size.Y, y1 = r.End.Y - (_hz - _hw) * r.Size.Y;
            DrawRect(new Rect2(r.Position.X, y0, r.Size.X, y1 - y0), new Color(1f, .45f, .1f, .75f));
            float ny = r.End.Y - _heat * r.Size.Y; DrawRect(new Rect2(r.Position.X - 12, ny - 3, r.Size.X + 24, 6), Colors.White);
            DrawRect(new Rect2(r.End.X + 30, r.End.Y - _heatScore / 100f * r.Size.Y, 14, _heatScore / 100f * r.Size.Y), new Color(.6f, .9f, .6f));
            DrawString(F, new Vector2(r.End.X + 50, r.Position.Y + 14), $"{HeatTime - _t:0.0} s", HorizontalAlignment.Left, -1, 14, Colors.White);
        }
        else if (_phase == 1)
        {
            float R = Mathf.Min(sz.X, sz.Y) * .38f;
            DrawArc(c, R * .3f, 0, Mathf.Tau, 48, new Color("ffd24a"), 2f + _tol * R * .6f);
            DrawArc(c, Mathf.Max(1, R * _ring), 0, Mathf.Tau, 48, Colors.White, 3f);
            DrawCircle(c, 10, new Color(1f, .5f, .2f));
            DrawString(F, new Vector2(20, 50), $"Strike {Math.Min(_strike + 1, Strikes)} / {Strikes}", HorizontalAlignment.Left, -1, 15, Colors.White);
        }
        else
        {
            var r = new Rect2(40, c.Y - 18, sz.X - 80, 36); DrawRect(r, new Color(.15f, .1f, .08f));
            float x0 = r.Position.X + (_qz - _qw) * r.Size.X, x1 = r.Position.X + (_qz + _qw) * r.Size.X;
            DrawRect(new Rect2(x0, r.Position.Y, x1 - x0, r.Size.Y), new Color(.3f, .6f, 1f, .75f));
            float mx = r.Position.X + _quench * r.Size.X; DrawRect(new Rect2(mx - 3, r.Position.Y - 10, 6, r.Size.Y + 20), new Color(1f, .5f + .5f * (1 - _quench), .3f));
        }
    }
}

public partial class Ui
{
    /// <summary>The minigame window (SmithGame.Run): the playfield, Auto-forge, and after the score a Continue that rolls and calls done.</summary>
    public void OpenSmithGame(string what, Action<int, bool, int> done)
    {
        var v = Frame("smithgame", "Smithing: " + what, new Vector2(720, 520), () => OpenSmithGame(what, done)); HideTip();
        int lv = SmithGame.SmithLevel;
        Row(v, $"Smithing level {lv}: zones {SmithGame.Widen * 100 - 100:0}% wider.   The score sets the success chance and the quality: Crude < 30, Common < 55, Fine < 75, Masterwork < 90, then Legendary.", Dim, 13);
        var game = new SmithGameCtl { CustomMinimumSize = new Vector2(680, 340) }; v.AddChild(game);
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 10); v.AddChild(row);
        bool fired = false;
        void Done(int score)
        {
            if (fired) return; fired = true;
            bool ok = SmithGame.Roll(score); int q = SmithGame.Quality(score);
            if (ok) { Sfx.Play("level"); Note($"Score {score}: {SmithGame.QualityNames[q]} work", UiTheme.Highlight); }
            else { Sfx.UiError(); Note($"Score {score}: the piece cracked ({SmithGame.Chance(score) * 100:0}% chance)", new Color(1f, .55f, .45f)); }
            LifeSkills.Award("smithing", 3 + score / 10f);
            done(score, ok, q);
        }
        int auto = SmithGame.AutoScore();
        var ab = Btn($"Auto-forge (score about {auto}, at most 55)", () => Done(auto), true); ab.FocusMode = Control.FocusModeEnum.None; row.AddChild(ab);
        var cont = Btn("Continue", () => { }, true); cont.FocusMode = Control.FocusModeEnum.None; cont.Disabled = true; row.AddChild(cont);
        int final = -1;
        game.Finished = s => { final = s; cont.Disabled = false; ab.Disabled = true; };
        cont.Pressed += () => { if (final >= 0) Done(final); };
        Lbl("Hold / press: left mouse, Space or pad A.   Esc leaves (nothing is paid).", 12, Dim, row).VerticalAlignment = VerticalAlignment.Center;
        Callable.From(() => { if (GodotObject.IsInstanceValid(game)) game.GrabFocus(); }).CallDeferred();
    }
}
