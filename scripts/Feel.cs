using Godot;

namespace TwinRealms;

/// <summary>Game feel: hit-stop (a tiny freeze on impact) and enemy recoil settings. Tuning lives in data/feel.json.</summary>
public static class Feel
{
    public static float Light = .035f, Combo = .055f, Power = .085f, Spell = .025f, CritBonus = .03f, KillBonus = .03f, Taken = .05f, MaxStop = .12f, StopScale = .05f;
    public static float RecoilTime = .2f, RecoilPush = .22f, RecoilSquash = .16f, RecoilBossMul = .4f;
    public static float Stride = 1.9f, LegSwing = .7f, ArmSwing = .2f, Bob = .07f, Lean = .16f, Breath = .012f;
    public static float GlowEnergy = .9f, GlowRange = 10f, LockTurn = 6f, Shoulder = .65f, ShoulderUp = .25f;
    // hero movement (feel.json "move"): ground speeds in m/s, sprint stamina drain per second, pause before stamina refills, refill per second
    public static float Run = 5.6f, Sprint = 8f, SprintDrain = 4f, SprintRegenDelay = .3f, StRegen = 24f;
    // sounds (feel.json "sound"): the weapon swing whoosh set (Sfx.PlaySwing) and the hero's landing thud (Player.Animate)
    public static bool SwingSet = true, LandSound = true;
    public static float SwingVol = 1f, SwingQuieterDb = 10f, SwingPitchVar = .06f, SwingVolVarDb = 2f, SwingPitchFollow = .35f, LandMinFall = 6f;
    static bool _loaded, _on;
    static ulong _until;

    public static void Load()
    {
        if (_loaded) return; _loaded = true;
        using var doc = JsonUtil.Load("res://data/feel.json"); var r = doc.RootElement;
        if (r.TryGetProperty("hitstop", out var h))
        {
            Light = JsonUtil.F(h, "light", Light); Combo = JsonUtil.F(h, "combo", Combo); Power = JsonUtil.F(h, "power", Power); Spell = JsonUtil.F(h, "spell", Spell);
            CritBonus = JsonUtil.F(h, "critBonus", CritBonus); KillBonus = JsonUtil.F(h, "killBonus", KillBonus); Taken = JsonUtil.F(h, "taken", Taken);
            MaxStop = JsonUtil.F(h, "max", MaxStop); StopScale = JsonUtil.F(h, "timeScale", StopScale);
        }
        if (r.TryGetProperty("recoil", out var c))
        {
            RecoilTime = JsonUtil.F(c, "time", RecoilTime); RecoilPush = JsonUtil.F(c, "push", RecoilPush); RecoilSquash = JsonUtil.F(c, "squash", RecoilSquash); RecoilBossMul = JsonUtil.F(c, "bossMul", RecoilBossMul);
        }
        if (r.TryGetProperty("move", out var mv))
        {
            Run = JsonUtil.F(mv, "run", Run); Sprint = JsonUtil.F(mv, "sprint", Sprint); SprintDrain = JsonUtil.F(mv, "sprintDrain", SprintDrain);
            SprintRegenDelay = JsonUtil.F(mv, "sprintRegenDelay", SprintRegenDelay); StRegen = JsonUtil.F(mv, "staminaRegen", StRegen);
        }
        if (r.TryGetProperty("glow", out var g)) { GlowEnergy = JsonUtil.F(g, "energy", GlowEnergy); GlowRange = JsonUtil.F(g, "range", GlowRange); }
        if (r.TryGetProperty("sound", out var sd))
        {
            static bool B(System.Text.Json.JsonElement e, string k, bool d) => e.TryGetProperty(k, out var v) ? v.ValueKind == System.Text.Json.JsonValueKind.True || (v.ValueKind != System.Text.Json.JsonValueKind.False && d) : d;
            SwingSet = B(sd, "swingSet", SwingSet); SwingVol = JsonUtil.F(sd, "swingVol", SwingVol); SwingQuieterDb = JsonUtil.F(sd, "swingQuieterDb", SwingQuieterDb);
            SwingPitchVar = JsonUtil.F(sd, "swingPitchVar", SwingPitchVar); SwingVolVarDb = JsonUtil.F(sd, "swingVolVarDb", SwingVolVarDb); SwingPitchFollow = JsonUtil.F(sd, "swingPitchFollow", SwingPitchFollow);
            LandSound = B(sd, "landSound", LandSound); LandMinFall = JsonUtil.F(sd, "landMinFall", LandMinFall);
        }
        if (r.TryGetProperty("camera", out var cm)) { LockTurn = JsonUtil.F(cm, "lockTurn", LockTurn); Shoulder = JsonUtil.F(cm, "shoulder", Shoulder); ShoulderUp = JsonUtil.F(cm, "shoulderUp", ShoulderUp); }
        if (r.TryGetProperty("walk", out var w))
        {
            Stride = JsonUtil.F(w, "stride", Stride); LegSwing = JsonUtil.F(w, "legSwing", LegSwing); ArmSwing = JsonUtil.F(w, "armSwing", ArmSwing);
            Bob = JsonUtil.F(w, "bob", Bob); Lean = JsonUtil.F(w, "lean", Lean); Breath = JsonUtil.F(w, "breath", Breath);
        }
    }

    /// <summary>Hit-stop length for a hit the player landed.</summary>
    public static float ForHit(HitInfo h, bool killed)
    {
        Load();
        float t = h.Kind switch { "light" => Light, "combo" => Combo, "power" => Power, _ => Spell };
        if (h.Crit) t += CritBonus; if (killed) t += KillBonus;
        return t;
    }

    // melee impact (feel.json "impact"): hit-stop seconds by weapon weight, crit/kill multipliers, camera kick distance, FOV pulse
    public static float ImpLight = .045f, ImpHeavy = .09f, ImpCrit = 1.5f, ImpKill = 1.6f, ImpMax = .14f, KickDist = .12f, FovPulse = 2f, FovPulseTime = .12f;
    static bool _impLoaded;
    static void LoadImpact()
    {
        if (_impLoaded) return; _impLoaded = true; Load();
        using var doc = JsonUtil.Load("res://data/feel.json");
        if (!doc.RootElement.TryGetProperty("impact", out var i)) return;
        ImpLight = JsonUtil.F(i, "light", ImpLight); ImpHeavy = JsonUtil.F(i, "heavy", ImpHeavy); ImpCrit = JsonUtil.F(i, "critMul", ImpCrit); ImpKill = JsonUtil.F(i, "killMul", ImpKill);
        ImpMax = JsonUtil.F(i, "max", ImpMax); KickDist = JsonUtil.F(i, "kick", KickDist); FovPulse = JsonUtil.F(i, "fovPulse", FovPulse); FovPulseTime = JsonUtil.F(i, "fovTime", FovPulseTime);
    }

    static System.Text.Json.JsonElement? _comboEl;
    /// <summary>A number from data/feel.json "combo" (chain rhythm cues), with a fallback.</summary>
    public static float ComboF(string key, float def)
    {
        if (_comboEl == null)
        {
            _comboEl = default(System.Text.Json.JsonElement);
            try { using var doc = JsonUtil.Load("res://data/feel.json"); if (doc.RootElement.TryGetProperty("combo", out var c)) _comboEl = c.Clone(); } catch { }
        }
        var el = _comboEl.Value; return el.ValueKind == System.Text.Json.JsonValueKind.Object ? JsonUtil.F(el, key, def) : def;
    }

    /// <summary>One entry point for a landed melee hit: hit-stop scaled by damage/maxHp and weapon weight (heavy = true), plus a camera kick along dir (world XZ).</summary>
    public static void Impact(float dmg, float maxHp, bool heavy, bool crit, bool kill, Vector3 dir, CameraRig? rig = null)
    {
        LoadImpact();
        float rel = Mathf.Clamp(dmg / Mathf.Max(1f, maxHp), 0f, 1f), sc = Mathf.Lerp(.8f, 1.4f, Mathf.Clamp(rel * 5f, 0f, 1f));
        float t = (heavy ? ImpHeavy : ImpLight) * sc * (crit ? ImpCrit : 1f) * (kill ? ImpKill : 1f);
        HitStop(Mathf.Min(t, ImpMax));
        // controller rumble: a tick on light hits, a thump on heavy / power hits, crits and kills
        if (heavy || crit || kill) Inputs.Rumble(heavy ? .5f : .35f, Mathf.Clamp((crit ? .8f : .55f) * sc, 0f, 1f), kill ? .22f : .14f);
        else Inputs.Rumble(.18f, 0f, .06f);
        rig?.Kick(dir, (heavy ? 1.5f : 1f) * sc * (crit ? 1.3f : 1f) * KickDist, heavy || crit);
    }

    /// <summary>Freeze the game for a few hundredths of a second. Overlapping calls extend to the latest end, never stack.</summary>
    public static void HitStop(float seconds)
    {
        Load(); seconds = Mathf.Min(seconds, MaxStop); if (seconds <= 0 || Net.Active) return;   // never slow time in a shared world
        if (!_on && !Mathf.IsEqualApprox((float)Engine.TimeScale, 1f)) return; // someone else owns time scale
        ulong end = Time.GetTicksMsec() + (ulong)(seconds * 1000f);
        if (end > _until) _until = end;
        _on = true; Engine.TimeScale = StopScale;
    }

    /// <summary>Called every frame (real time) to end the freeze.</summary>
    public static void Tick()
    {
        ulong now = Time.GetTicksMsec();
        if (_on && now >= _until) { _on = false; Engine.TimeScale = _slow ? _slowScale : 1.0; }
        if (_slow && now >= _slowUntil) { _slow = false; if (!_on) Engine.TimeScale = 1.0; }
    }

    static bool _slow; static ulong _slowUntil; static double _slowScale = 1.0;
    /// <summary>Slow motion for a perfect dodge; real-time length, ended by Tick (Ui always processes). Local game only.</summary>
    public static void SlowMo(float scale, float seconds)
    {
        if (seconds <= 0 || Net.Active || _slow || (!_on && !Mathf.IsEqualApprox((float)Engine.TimeScale, 1f))) return;
        _slow = true; _slowScale = scale; _slowUntil = Time.GetTicksMsec() + (ulong)(seconds * 1000f); if (!_on) Engine.TimeScale = scale;   // during a hit-stop the slow-mo starts when it ends
    }
}
