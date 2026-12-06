using System;
using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>Saved with the hero (PlayerStats.CorgiPal): the corgi companion, the Navi Chow debuff and the one-warning flag. Older saves load with none.</summary>
public class CorgiSave
{
    public bool Owned; public string Name = "Corgi"; public float Happy = 80;
    /// <summary>Navi Chow: survives death and logout; taming gains are much lower; cleansed only at a Corgi Shrine (half the gold and a level).</summary>
    public bool Chow;
    /// <summary>The corgi's one warning was given: the next harm starts the devour cutscene (cleared again after it).</summary>
    public bool Warned;
    /// <summary>The corgi form's health left (-1 = full).</summary>
    public float FormHp = -1;
    public int Tamed, Eaten, Cleansed;
}

/// <summary>
/// The Corgi (2026-12-06, data/corgi.json): rare wild corgis spawned near towns on meadows, taming by affection, the one owned companion
/// (it follows, loots and digs, never fights), the corgi form (PlayerCorgi.cs), the harm rule (one warning, then the devour cutscene,
/// CorgiCutscene.cs), the Navi Chow debuff and the Corgi Shrines (landmarks kind "corgishrine"). Ticked by the hero (Player._PhysicsProcess).
/// Wild corgis are local to each game; the owned one is drawn following its owner on friends' screens (PeerInfo.Corgi, RemoteHeroCorgi.cs).
/// </summary>
public static class CorgiWorld
{
    // ---------------------------------------------------------------- data
    static JsonElement _r; static bool _loaded; static readonly Dictionary<string, string[]> _lines = new();
    static void Load()
    {
        if (_loaded) return; _loaded = true;
        try { using var doc = JsonUtil.Load("res://data/corgi.json"); _r = doc.RootElement.Clone(); }
        catch (Exception e) { GD.PushWarning("corgi.json: " + e.Message); }
    }
    static JsonElement Sec(string s) { Load(); return _r.ValueKind == JsonValueKind.Object && _r.TryGetProperty(s, out var o) && o.ValueKind == JsonValueKind.Object ? o : default; }
    public static float F(string sec, string key, float d) { Load(); var o = sec == "" ? _r : Sec(sec); return o.ValueKind == JsonValueKind.Object ? JsonUtil.F(o, key, d) : d; }
    public static string[] Arr(string sec, string key)
    {
        string k = sec + "." + key; if (_lines.TryGetValue(k, out var a)) return a;
        var o = Sec(sec); var l = new List<string>();
        if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var ar) && ar.ValueKind == JsonValueKind.Array) foreach (var x in ar.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) l.Add(x.GetString() ?? "");
        return _lines[k] = l.ToArray();
    }
    /// <summary>A [lo, hi] pair in the data.</summary>
    public static (float lo, float hi) Range(string sec, string key, float lo, float hi)
    {
        var o = Sec(sec);
        if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() >= 2) return (a[0].GetSingle(), Mathf.Max(a[0].GetSingle(), a[1].GetSingle()));
        return (lo, hi);
    }
    /// <summary>What an owned corgi digs up (owned.finds: weighted; mat with n [lo, hi], or gold [lo, hi]).</summary>
    public static bool RollFind(out string mat, out int n, out int gold)
    {
        mat = ""; n = 0; gold = 0; var o = Sec("owned");
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("finds", out var fs) || fs.ValueKind != JsonValueKind.Array) return false;
        float tot = 0; foreach (var f in fs.EnumerateArray()) tot += JsonUtil.F(f, "w", 1);
        float r = GD.Randf() * tot;
        foreach (var f in fs.EnumerateArray())
        {
            r -= JsonUtil.F(f, "w", 1); if (r > 0) continue;
            static int Roll(JsonElement f, string k) { if (!f.TryGetProperty(k, out var a) || a.ValueKind != JsonValueKind.Array || a.GetArrayLength() < 2) return 1; int lo = a[0].GetInt32(), hi = Math.Max(lo, a[1].GetInt32()); return lo + (int)(GD.Randi() % (uint)(hi - lo + 1)); }
            if (f.TryGetProperty("gold", out _)) { gold = Roll(f, "gold"); return true; }
            mat = JsonUtil.S(f, "mat", ""); n = Roll(f, "n"); return mat != "";
        }
        return false;
    }
    public static string Line(string key) { var a = Arr("lines", key); return a.Length == 0 ? "" : a[(int)(GD.Randi() % (uint)a.Length)]; }
    public static float Height => F("", "height", .56f);
    public static float FlyMul => F("form", "flySpeedMul", .7f);
    public static float DigMul => F("form", "digMul", 3f);

    public static CorgiSave Save => Game.D.CorgiPal ??= new CorgiSave();
    public static bool Chow => Game.D?.CorgiPal?.Chow == true;
    /// <summary>The owned corgi's node out in the world (null while none).</summary>
    public static Corgi? Pal;
    static float Now => Time.GetTicksMsec() / 1000f;

    // ---------------------------------------------------------------- every hero physics frame
    static float _spawnT = 8f, _shrineT; static bool _registered; static Player? _last;
    public static void Tick(Player p, float dt)
    {
        if (!_registered) { _registered = true; Register(); }
        if (p != _last) { _last = p; _spawnT = 8f; }   // a new hero / a new world: forget the old corgis
        var s = Save;
        // the companion: out beside its owner (hidden while the hero wears its shape)
        if (s.Owned && (Pal == null || !GodotObject.IsInstanceValid(Pal)) && !p.Dead) Pal = SpawnAt(p, BehindOf(p), true);
        if (!s.Owned && Pal != null && GodotObject.IsInstanceValid(Pal) && Pal.Owned) Pal.GoWild();
        if (Pal != null && GodotObject.IsInstanceValid(Pal) && !Pal.Owned) Pal = null;
        if (s.Owned) { s.Happy = Mathf.Max(0, s.Happy - F("owned", "happyDecayPerMin", .6f) / 60f * dt); }
        _spawnT -= dt; if (_spawnT <= 0) { _spawnT = Mathf.Max(3f, F("spawn", "every", 25)); SpawnTick(p); }
        _shrineT -= dt; if (_shrineT <= 0) { _shrineT = 1f; ShrineTick(p); }
    }

    static Vector3 BehindOf(Player p) { var f = p.Facing(); var side = f.Cross(Vector3.Up); var at = p.GlobalPosition - f * 2.2f + side * 1.2f; return new Vector3(at.X, p.GlobalPosition.Y + .4f, at.Z); }

    public static Corgi? SpawnAt(Player p, Vector3 at, bool owned)
    {
        var parent = p.GetParent(); if (parent == null) return null;
        if (!BlockWorld.Open(at, .8f)) at = p.GlobalPosition + Vector3.Up * .3f;
        var c = new Corgi { Owned = owned, Name = owned ? "CorgiPal" : "CorgiWild" };
        parent.AddChild(c); c.GlobalPosition = at; c.ResetPhysicsInterpolation();
        return c;
    }

    static void SpawnTick(Player p)
    {
        // a wild one far away goes home
        float far = F("spawn", "despawn", 120); int wild = 0;
        for (int i = Corgi.All.Count - 1; i >= 0; i--)
        {
            var c = Corgi.All[i]; if (!GodotObject.IsInstanceValid(c) || c.Owned || c.Cut) continue;
            if (c.GlobalPosition.DistanceTo(p.GlobalPosition) > far || Dungeon.Active) { c.QueueFree(); continue; }
            wild++;
        }
        if (Dungeon.Active || Arenas.Active || p.Dead || wild >= (int)F("spawn", "maxWild", 2) || GD.Randf() > F("spawn", "chance", .16f)) return;
        var hp = p.GlobalPosition; bool nearTown = false; float nt = F("spawn", "nearTown", 190), mt = F("spawn", "minFromTown", 30);
        foreach (var t in TownZones.All) { float d = new Vector2(hp.X - t.X, hp.Z - t.Z).Length(); if (d < t.R + nt) { nearTown = true; break; } }
        if (!nearTown) return;
        var biomes = Arr("spawn", "biomes");
        for (int k = 0; k < 6; k++)
        {
            float a = GD.Randf() * Mathf.Tau, r = (float)GD.RandRange(F("spawn", "distMin", 18), F("spawn", "distMax", 34));
            float x = hp.X + Mathf.Cos(a) * r, z = hp.Z + Mathf.Sin(a) * r;
            bool inTown = false; foreach (var t in TownZones.All) if (new Vector2(x - t.X, z - t.Z).Length() < t.R + mt) { inTown = true; break; }
            if (inTown) continue;
            string b = Wildlife.BiomeAt(x, z); if (Array.IndexOf(biomes, b) < 0) continue;
            float g = World.GroundAt(x, z); if (g < Lands.WaterAt(x, z) + .3f) continue;
            var at = World.OnGround(x, z, .5f); if (BlockWorld.Enabled && !BlockWorld.Open(at, .8f)) continue;
            SpawnAt(p, at, false); Flag.Event($"CORGI wild spawned at {x:0},{z:0} ({b})"); return;
        }
    }

    // ---------------------------------------------------------------- taming, release, loss
    public static void Tame(Corgi c)
    {
        var s = Save; if (s.Owned) { Ui.Note("You already have a corgi companion", new Color(1f, .7f, .55f)); return; }
        s.Owned = true; s.Happy = 85; s.Tamed++; s.FormHp = -1; c.Owned = true; c.Name = "CorgiPal"; Pal = c;
        c.Say(Line("tamed"), 3f); c.Cheer();
        Ui.Banner("A corgi chose you!", $"{s.Name} is your companion now. Pets window ({Inputs.KeyOf(Inputs.PetsUi)}): corgi form and release");
        Chat.System($"{s.Name} the corgi is now your companion. It follows you, fetches loot and digs up little finds.");
        Sfx.Play("level", .6f); Game.Notify(); Flag.Event("CORGI tamed");
    }
    /// <summary>Release (after the confirm in the Pets window): back to the wild, where it stands.</summary>
    public static void Release()
    {
        var s = Save; if (!s.Owned) return;
        if (Player.Instance is { CorgiForm: true } p) p.CorgiFormEnd(true);
        s.Owned = false; s.FormHp = -1;
        if (Pal != null && GodotObject.IsInstanceValid(Pal)) { Pal.Say(Line("release"), 3f); Pal.GoWild(); }
        Pal = null; Chat.System($"{s.Name} trots back to the wild."); Game.Notify(); Flag.Event("CORGI released");
    }
    /// <summary>The companion is lost (its form died, or it devoured its owner): it runs wild where it is.</summary>
    public static void LoseCorgi(Vector3 at)
    {
        var s = Save; if (!s.Owned) return;
        s.Owned = false; s.FormHp = -1;
        if (Pal != null && GodotObject.IsInstanceValid(Pal)) { if (!Pal.Visible || Pal.GlobalPosition.DistanceTo(at) > 30f) Pal.Teleport(at + Vector3.Up * .3f); Pal.Visible = true; Pal.GoWild(); }
        else if (Player.Instance is { } p) SpawnAt(p, at + Vector3.Up * .3f, false);
        Pal = null; Game.Notify(); Flag.Event("CORGI lost");
    }

    // ---------------------------------------------------------------- harm: one warning, then the cutscene
    static float _graceUntil;
    /// <summary>The hero harmed this corgi (a blow, a shot, an area spell).</summary>
    public static void Harm(Corgi c)
    {
        if (CorgiCutscene.Active || c.Cut || Player.Instance is not { Dead: false } p) return;
        if (Now < c.HarmCd || Now < _graceUntil) return; c.HarmCd = Now + F("harm", "hitCd", .5f);
        var s = Save; c.Flinch();
        if (!s.Warned)
        {
            s.Warned = true; _graceUntil = Now + F("harm", "graceAfterWarn", 2.5f);
            string w = Line("warn"); c.Say(w, 4.5f); Chat.System($"Corgi: \"{w}\"");
            Sfx.Play("roar", .25f, 1.9f); Flag.Event("CORGI warned"); Game.Notify();
            return;
        }
        Flag.Event("CORGI devour cutscene"); CorgiCutscene.Play(c, p);
    }
    /// <summary>The end of the cutscene: the hero dies, loses the corgi (if owned), half the gold, and gets Navi Chow.</summary>
    public static void Devoured(Corgi? c, Player p)
    {
        var d = Game.D; var s = Save;
        if (s.Owned) LoseCorgi(c != null && GodotObject.IsInstanceValid(c) ? c.GlobalPosition : p.GlobalPosition);
        int lost = Mathf.FloorToInt(d.Gold * Mathf.Clamp(F("harm", "goldLoss", .5f), 0, 1)); d.Gold -= lost;
        s.Chow = true; s.Warned = false; s.Eaten++;
        p.CorgiKill();
        Ui.Banner("Devoured!", $"You lost {lost} gold. Navi Chow: corgis remember your taste.");
        Chat.System($"You were eaten by a corgi. -{lost} gold. Debuff: Navi Chow (taming is much harder; a Corgi Shrine can cleanse it).");
        Game.Notify();
    }
    /// <summary>Affection gains are this much smaller under Navi Chow.</summary>
    public static float GainMul => Chow ? Mathf.Clamp(F("affection", "chowMul", .15f), 0, 1) : 1f;

    // ---------------------------------------------------------------- hits from the hero (zero allocation: called from hit loops)
    static readonly Vector3 Up = Vector3.Up;
    /// <summary>A melee blade sweep (PlayerCombat.SweepTick): true when it struck a corgi.</summary>
    public static bool Swept(Vector3 a0, Vector3 b0, Vector3 a1, Vector3 b1, float r)
    {
        for (int i = 0; i < Corgi.All.Count; i++)
        {
            var c = Corgi.All[i]; if (!c.Hittable || c.GlobalPosition.DistanceSquaredTo(a1) > 36f) continue;
            if (Hitbox.Sweep(a0, b0, a1, b1, r, c.Body, out _)) { Harm(c); return true; }
        }
        return false;
    }
    /// <summary>A shot's step from -> to (Projectile.cs): the corgi it went into (and where), or false.</summary>
    public static bool Shot(Vector3 from, Vector3 to, out Vector3 at)
    {
        at = to;
        for (int i = 0; i < Corgi.All.Count; i++)
        {
            var c = Corgi.All[i]; if (!c.Hittable) continue;
            var ep = c.GlobalPosition; var seg = to - from; float sl2 = seg.X * seg.X + seg.Z * seg.Z;
            float k = sl2 < 1e-6f ? 1f : Mathf.Clamp(((ep.X - from.X) * seg.X + (ep.Z - from.Z) * seg.Z) / sl2, 0f, 1f);
            var p = from + seg * k; float dy = p.Y - ep.Y;
            if (new Vector2(ep.X - p.X, ep.Z - p.Z).Length() < .45f && dy > -.3f && dy < .9f) { at = p; Harm(c); return true; }
        }
        return false;
    }
    /// <summary>An area (a blast, a slam, an aura, an orbit) of radius r at a point.</summary>
    public static void Area(Vector3 at, float r)
    {
        for (int i = 0; i < Corgi.All.Count; i++)
        {
            var c = Corgi.All[i]; if (!c.Hittable) continue; var p = c.GlobalPosition;
            if (new Vector2(p.X - at.X, p.Z - at.Z).Length() - .3f < r && Mathf.Abs(p.Y - at.Y) < 4f) Harm(c);
        }
    }
    /// <summary>A dash line (PathHit).</summary>
    public static void Path(Vector3 a, Vector3 b, float r)
    {
        for (int i = 0; i < Corgi.All.Count; i++)
        {
            var c = Corgi.All[i]; if (!c.Hittable) continue; var p = c.GlobalPosition; var ab = b - a; ab.Y = 0;
            float t = ab.LengthSquared() > .01f ? Mathf.Clamp(new Vector3(p.X - a.X, 0, p.Z - a.Z).Dot(ab) / ab.LengthSquared(), 0, 1) : 0;
            var cp = a + ab * t; if (new Vector2(p.X - cp.X, p.Z - cp.Z).Length() < r + .3f && Mathf.Abs(p.Y - a.Y) < 4f) Harm(c);
        }
    }
    /// <summary>A cone in front of the hero (ArcHit): yaw, half angle, range.</summary>
    public static void Arc(Vector3 from, float yaw, float arc, float range)
    {
        for (int i = 0; i < Corgi.All.Count; i++)
        {
            var c = Corgi.All[i]; if (!c.Hittable) continue; var d = c.GlobalPosition - from; d.Y = 0; float dist = d.Length() - .3f;
            if (dist > range || Mathf.Abs(c.GlobalPosition.Y - from.Y) > 3.5f) continue;
            if (dist > .6f && arc < Mathf.Pi - .01f && Mathf.Abs(Util.AngDiff(yaw, Util.YawTo(d.X, d.Z))) > arc) continue;
            Harm(c);
        }
    }

    // ---------------------------------------------------------------- bones from hunted animals (Enemy death)
    public static void Killed(Enemy e)
    {
        if (e.PetBody || !GodotObject.IsInstanceValid(e) || GD.Randf() > F("bones", "killChance", .3f)) return;
        string k = e.Def.Kind; if (!(k is "quad" or "beast" or "animal" || e.Def.Flee)) return;
        var d = Game.D; d.Mats["bone"] = d.Mats.GetValueOrDefault("bone") + 1;
        FloatText.Spawn(e, e.GlobalPosition + Vector3.Up * 1.2f, "+1 Bone", new Color(.95f, .92f, .84f), .8f);
    }

    // ---------------------------------------------------------------- Navi Chow and the shrines
    /// <summary>
    /// One level lost (the shrine's price). Level -1, the experience kept but below the new need; that level's attribute, skill tree and
    /// skill rank points come off the UNSPENT pools, which may go below zero as a debt the next level-ups pay first (nothing already
    /// spent is undone, so the tree, skills and attributes stay valid; the same totals AttrRefund / the tree recount compute from the
    /// level); the class growth step that level gave is taken back; every level-based stat follows through the stat pipeline.
    /// </summary>
    public static bool LoseLevel(PlayerStats d)
    {
        if (d.Level <= 1) { d.Xp = 0; return false; }
        if ((d.Level - 1) % AttrRefund.Every == 0) foreach (var kv in AttrRefund.Growth(d.Class)) d.AddAttr(kv.Key, -kv.Value);
        d.Level--;
        d.AttrPts -= Progression.AttrPerLevel; d.SkillPts -= Progression.TreePerLevel; d.RankPts -= Progression.RankPerLevel;
        d.Xp = Math.Clamp(d.Xp, 0, Math.Max(0, d.XpNeed() - 1));
        return true;
    }
    public static int CleanseCost => Mathf.CeilToInt(Game.D.Gold * Mathf.Clamp(F("shrine", "goldCost", .5f), 0, 1));
    public static void Cleanse(Player p)
    {
        var d = Game.D; var s = Save; if (!s.Chow) return;
        int cost = CleanseCost; d.Gold -= cost; int was = d.Level; bool lost = LoseLevel(d);
        s.Chow = false; s.Cleansed++;
        Game.Notify();
        p.Hp = Mathf.Min(p.Hp, d.MaxHp()); p.Mp = Mathf.Min(p.Mp, d.MaxMp()); p.St = Mathf.Min(p.St, d.MaxSt());
        string lv = lost ? $"level {was} -> {d.Level}" + (d.AttrPts < 0 || d.SkillPts < 0 || d.RankPts < 0 ? " (the points that level gave are owed: your next level-ups pay them back first)" : "") : "your experience";
        Ui.Banner("Navi Chow cleansed", $"-{cost} gold, {lv}");
        Chat.System($"The Corgi Shrine cleansed Navi Chow: -{cost} gold, {lv}. Corgis trust you again.");
        Fx.Ring(p.GlobalPosition, 3f, new Color(1f, .85f, .45f), .7f); Sfx.Play("heal");
        Flag.Event($"CORGI chow cleansed (-{cost} gold, {lv})");
    }

    static readonly Dictionary<string, CorgiShrine> _shrines = new();
    static void ShrineTick(Player p)
    {
        var hp = p.GlobalPosition;
        foreach (var m in Landmarks.All)
        {
            if (m.Kind != "corgishrine") continue;
            float d = new Vector2(m.X - hp.X, m.Z - hp.Z).Length();
            bool have = _shrines.TryGetValue(m.Id, out var n) && GodotObject.IsInstanceValid(n);
            if (d < 90f && !have && !Dungeon.Active)
            {
                var parent = p.GetParent(); if (parent == null) continue;
                n = new CorgiShrine { Mark = m, Name = "CorgiShrine_" + m.Id }; parent.AddChild(n); _shrines[m.Id] = n;
            }
            else if ((d > 110f || Dungeon.Active) && have) { n!.QueueFree(); _shrines.Remove(m.Id); }
        }
    }

    // ---------------------------------------------------------------- multiplayer: "name|form" of the owned corgi ("" = none)
    public static string NetSig()
    {
        var s = Game.D?.CorgiPal; if (s == null || !s.Owned) return "";
        return s.Name.Replace("|", "/") + "|" + (Player.Instance?.CorgiForm == true ? "1" : "0");
    }

    // ---------------------------------------------------------------- the HUD: the Navi Chow icon is drawn by Hud.DrawBuffRow; the form's health bar here
    public static void HudFormBar(Control hud, Player p, Vector2 at, float w)
    {
        if (!p.CorgiForm || p.CorgiFormMax <= 0) return;
        float f = Mathf.Clamp(p.CorgiFormHp / p.CorgiFormMax, 0, 1);
        hud.DrawRect(new Rect2(at, new Vector2(w, 7)), new Color(.05f, .04f, .05f, .8f));
        hud.DrawRect(new Rect2(at + new Vector2(1, 1), new Vector2((w - 2) * f, 5)), new Color(1f, .55f, .7f));
        hud.DrawRect(new Rect2(at, new Vector2(w, 7)), new Color(1f, .82f, .4f), false, 1f);
    }

    // ---------------------------------------------------------------- dev
    static void Register()
    {
        Commands.Register("corgi", "Corgis: corgi (spawn one by you) | corgi tame | corgi chow [off] | corgi shrine | corgi form | corgi clear | corgi info", a =>
        {
            if (Player.Instance is not { } p) return "no hero";
            var s = Save; string w = a.Length > 0 ? a[0] : "";
            switch (w)
            {
                case "":
                {
                    var c = SpawnAt(p, p.GlobalPosition + p.Facing() * 3f + Vector3.Up * .4f, false);
                    return c == null ? "no place" : "a wild corgi appears in front of you";
                }
                case "tame":
                {
                    if (s.Owned) return "you already have one (corgi clear first)";
                    Corgi? best = null; float bd = 30f;
                    foreach (var c in Corgi.All) if (!c.Owned && !c.Cut && c.GlobalPosition.DistanceTo(p.GlobalPosition) < bd) { bd = c.GlobalPosition.DistanceTo(p.GlobalPosition); best = c; }
                    best ??= SpawnAt(p, p.GlobalPosition + p.Facing() * 2f + Vector3.Up * .4f, false);
                    if (best == null) return "no place"; Tame(best); return "tamed";
                }
                case "chow":
                    s.Chow = !(a.Length > 1 && a[1] == "off"); Game.Notify(); return s.Chow ? "Navi Chow applied" : "Navi Chow removed";
                case "shrine":
                {
                    Landmarks.Mark? best = null; float bd = float.MaxValue;
                    foreach (var m in Landmarks.All) { if (m.Kind != "corgishrine") continue; float d = new Vector2(m.X - p.GlobalPosition.X, m.Z - p.GlobalPosition.Z).Length(); if (d < bd) { bd = d; best = m; } }
                    if (best == null) return "no Corgi Shrine in this world (landmarks list corgishrine)";
                    var f = best.W(0, 6f); var from = World.OnGround(f.X, f.Y, .6f); p.Teleport(from, Mathf.Atan2(-(best.X - from.X), -(best.Z - from.Z)));
                    return $"at {best.Id} {best.X:0},{best.Z:0} ({bd:0} m away)";
                }
                case "form": p.CorgiFormToggle(); return p.CorgiForm ? "corgi form" : "back to yourself";
                case "clear":
                    if (p.CorgiForm) p.CorgiFormEnd(true);
                    if (Pal != null && GodotObject.IsInstanceValid(Pal)) Pal.QueueFree();
                    Game.D.CorgiPal = new CorgiSave(); Pal = null; Game.Notify(); return "corgi save cleared (no corgi, no Navi Chow, no warning)";
                case "warn": s.Warned = a.Length > 1 && a[1] == "off" ? false : true; return "warned " + s.Warned;
                default:
                    return $"owned {s.Owned} ({s.Name}, happy {s.Happy:0})  chow {s.Chow}  warned {s.Warned}  form {p.CorgiForm} hp {p.CorgiFormHp:0}/{p.CorgiFormMax:0}  wild near {Corgi.All.Count - (Pal != null ? 1 : 0)}  tamed {s.Tamed} eaten {s.Eaten} cleansed {s.Cleansed}";
            }
        });
    }
}

/// <summary>
/// A Corgi Shrine (landmarks kind "corgishrine"): the little roofed plinth is blocks (Landmarks.CorgiShrine); this node is the golden
/// corgi statue on it and its Interact: cleansing Navi Chow after a confirm that shows the price (half the gold and one level).
/// Made by CorgiWorld while the hero is near.
/// </summary>
public partial class CorgiShrine : Node3D, IInteractable
{
    public Landmarks.Mark Mark = null!;
    CreatureModel? _statue; float _confirmT, _t;
    public string Prompt
    {
        get
        {
            var s = CorgiWorld.Save; var d = Game.D;
            if (!s.Chow) return "Corgi Shrine (pray: no Navi Chow on you)";
            string lvl = d.Level > 1 ? $"level {d.Level} -> {d.Level - 1}" : "your experience (level 1)";
            return _confirmT > 0 ? $"Really cleanse? Pay {CorgiWorld.CleanseCost} gold and lose {lvl}" : $"Cleanse Navi Chow (costs {CorgiWorld.CleanseCost} gold and one level)";
        }
    }
    public bool CanInteract => !CorgiCutscene.Active;
    public void Interact()
    {
        if (Player.Instance is not { Dead: false } p) return;
        if (!CorgiWorld.Save.Chow) { Ui.Note("The shrine corgi looks pleased with you.", new Color(1f, .85f, .5f)); Fx.Burst(GlobalPosition + Vector3.Up * .9f, new Color(1f, .6f, .75f), 8, 1.5f, .8f, .1f, -1f); Sfx.Play("pickup"); return; }
        if (_confirmT <= 0) { _confirmT = 6f; Ui.Note($"Press again to pay {CorgiWorld.CleanseCost} gold and one level", new Color(1f, .8f, .5f)); Sfx.Play("click"); return; }
        _confirmT = 0; CorgiWorld.Cleanse(p);
        Fx.Burst(GlobalPosition + Vector3.Up * .9f, new Color(1f, .85f, .45f), 26, 3f, 1f, .12f, -1f);
    }

    public override void _Ready()
    {
        AddToGroup("interact");
        var m = Mark; float y = Structures.On ? m.By + 1f : World.GroundAt(m.X, m.Z);
        GlobalPosition = new Vector3(m.X, y, m.Z); Rotation = new Vector3(0, m.Yaw, 0);
        _statue = CreatureModel.Make("corgi", .85f, new Color(1f, .82f, .38f), true);
        if (_statue != null)
        {
            AddChild(_statue); _statue.Tick(.016f); Corgi.PoseStatue(_statue); _statue.SetProcess(false);
            _statue.Rotation = new Vector3(0, Mathf.Pi, 0);   // facing the shrine's front (+Z: the blueprint's open side)
        }
        if (!Structures.On) AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(1, .3f, 1) }, Position = new Vector3(0, .15f, 0), MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(.6f, .58f, .55f) } });
    }
    public override void _Process(double delta)
    {
        float dt = (float)delta; _t -= dt; if (_confirmT > 0) _confirmT -= dt;
        if (_t > 0) return; _t = 3f;
        if (_statue != null && CorgiWorld.Chow && Player.Instance is { } p && p.GlobalPosition.DistanceTo(GlobalPosition) < 14f)
            Fx.Burst(GlobalPosition + Vector3.Up * 1.1f, new Color(1f, .7f, .8f), 4, .8f, .9f, .08f, -1f);   // every few seconds it beckons a hero with Navi Chow
    }
}
