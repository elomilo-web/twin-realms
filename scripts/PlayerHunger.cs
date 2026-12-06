using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Hunger (data/hunger.json; format in its "_help"). A meter from 0 to max, saved with the hero (PlayerStats.Stead.Hunger, -1 = full).
/// It drains slowly with play time, faster while sprinting, fighting or swimming, not at all (or gently) inside a town. Dishes
/// (Cooking.Eat) and raw foods (a click in the pack's Materials tab) fill it. Natural regeneration eats food (PlayerRegen.cs). Well fed:
/// it runs faster. Hungry: slower (a "hunger" debuff in the buff row). Starving: none, and health and mana drain (health never below 1).
/// When it runs low the hero eats something from the pack by itself (autoEat), so it nags without being a chore.
/// </summary>
public static class Hunger
{
    static JsonDocument? _doc; static JsonElement _r;
    static readonly Dictionary<string, float> _raw = new();
    static void Load()
    {
        if (_doc != null) return;
        _doc = JsonUtil.Load("res://data/hunger.json"); _r = _doc.RootElement;
        if (_r.TryGetProperty("raw", out var raw) && raw.ValueKind == JsonValueKind.Object)
            foreach (var p in raw.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) _raw[p.Name] = p.Value.GetSingle();
    }
    public static float F(string k, float d) { Load(); return JsonUtil.F(_r, k, d); }
    static JsonElement? Sub(string k) { Load(); return _r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Object ? v : null; }
    public static bool Off { get { Load(); return _r.TryGetProperty("off", out var o) && o.ValueKind == JsonValueKind.True; } }
    public static float Max => Mathf.Max(1f, F("max", 100));
    /// <summary>The meter now (0..Max).</summary>
    public static float Value
    {
        get { float h = Stead.S.Hunger; return h < 0 ? Max : Mathf.Min(h, Max); }
        set => Stead.S.Hunger = Mathf.Clamp(value, 0, Max);
    }
    public static float Frac => Value / Max;
    public static void Fill(float n) { if (n <= 0 || Off) return; Value += n; }
    /// <summary>What a dish fills: its "hunger" in data/cooking.json, else dishBase + dishPerHeal x its heal share.</summary>
    public static float DishValue(Cooking.Recipe r) => r.Hunger >= 0 ? r.Hunger : F("dishBase", 18) + F("dishPerHeal", 60) * r.Heal;
    /// <summary>What a raw material fills (data/hunger.json raw; "fish_*" = any fish), 0 = not a food.</summary>
    public static float RawValue(string mat)
    {
        Load(); if (_raw.TryGetValue(mat, out var v)) return v;
        return mat.StartsWith("fish_") && _raw.TryGetValue("fish_*", out var f) ? f : 0;
    }
    /// <summary>Eats one raw food from the pack.</summary>
    public static bool EatRaw(string mat)
    {
        var d = Game.D; var p = Player.Instance; float v = RawValue(mat);
        if (v <= 0 || p == null || p.Dead || d.Mats.GetValueOrDefault(mat) <= 0) return false;
        if (Value >= Max - .5f) { Ui.Note("You are not hungry", Ui.Dim); return false; }
        d.Mats[mat]--; if (d.Mats[mat] <= 0) d.Mats.Remove(mat);
        Fill(v); Sfx.Play("heal", .45f, 1.35f);
        Ui.Note($"You eat the {GatherDb.Mat(mat).Name} (+{v:0} food, {Value:0}/{Max:0})", GatherDb.Mat(mat).Col.Lightened(.3f));
        Game.Notify(); return true;
    }
    /// <summary>The pack's Materials tab (UiStations.SteadPackCell): a raw food says what it fills and is eaten with a click.</summary>
    public static void PackCell(ItemSlot cell, string mat, Action reopen)
    {
        if (Off || Cooking.ByFood(mat) != null) return; float v = RawValue(mat); if (v <= 0) return;
        cell.TooltipText += $"\nClick: eat it raw (+{v:0} food). Cooked dishes fill far more.";
        cell.Clicked += _ => { if (EatRaw(mat)) reopen(); };
    }
    /// <summary>A food to eat by itself when the meter runs low: raw foods first (the most filling), else the cheapest dish.</summary>
    public static bool AutoEat()
    {
        var a = Sub("autoEat"); if (a is not { } ae || !(ae.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True)) return false;
        if (Value > JsonUtil.F(ae, "below", 20)) return false;
        bool dishFirst = ae.TryGetProperty("preferDishes", out var pd) && pd.ValueKind == JsonValueKind.True;
        var m = Game.D.Mats;
        string? raw = m.Where(kv => kv.Value > 0 && Cooking.ByFood(kv.Key) == null && RawValue(kv.Key) > 0).OrderByDescending(kv => RawValue(kv.Key)).Select(kv => kv.Key).FirstOrDefault();
        string? dish = m.Where(kv => kv.Value > 0 && Cooking.ByFood(kv.Key) != null).OrderBy(kv => Cooking.ByFood(kv.Key)!.Value).Select(kv => kv.Key).FirstOrDefault();
        if (dishFirst && dish != null) return Cooking.Eat(dish);
        if (raw != null) return EatRaw(raw);
        return dish != null && Cooking.Eat(dish);
    }
    static (string, Color, Color)? _hud;
    /// <summary>data/hunger.json hud: the label and the full / low colours.</summary>
    public static (string label, Color full, Color low) HudLook()
    {
        if (_hud is { } c) return c;
        string l = "FOOD", fu = "e8a040", lo = "c04030";
        if (Sub("hud") is { } h) { l = JsonUtil.S(h, "label", l); fu = JsonUtil.S(h, "full", fu); lo = JsonUtil.S(h, "low", lo); }
        var r = (l, Color.HtmlIsValid(fu) ? new Color(fu) : new Color("e8a040"), Color.HtmlIsValid(lo) ? new Color(lo) : new Color("c04030")); _hud = r; return r;
    }
    /// <summary>The state word for the HUD: Well fed / Fed / Hungry / Starving.</summary>
    public static string State(float h) => h <= 0 ? "Starving" : h <= F("hungry", 25) ? "Hungry" : h >= F("wellFed", 75) ? "Well fed" : "Fed";
}

public partial class Player
{
    float _hungerT, _hungerEatT, _starveNoteT; bool _hungerDebuff;
    const string HungerBuff = "hunger";
    /// <summary>Every physics frame (Stead.cs SteadTick): drain, the well-fed heal, starvation, the hungry debuff and eating by itself.</summary>
    void HungerTick(float dt)
    {
        if (Hunger.Off || Dead || Game.D == null) { if (_hungerDebuff) { Buffs.RemoveAll(b => b.id == HungerBuff); _hungerDebuff = false; Game.RecalcTree(); } return; }
        float h = Hunger.Value, mul = 1f;
        if (Sprinting) mul *= Hunger.F("sprintMul", 2.2f);
        if (InCombat) mul *= Hunger.F("combatMul", 1.6f);
        if (Swimming) mul *= Hunger.F("swimMul", 1.8f);
        if (Dungeon.Active) mul *= Hunger.F("dungeonMul", 1f);
        else if (TownZones.At(GlobalPosition.X, GlobalPosition.Z) != null) mul *= Hunger.F("townMul", 0f);
        if (Arenas.Active) mul = 0;
        h = Mathf.Max(0, h - Hunger.F("drain", .9f) / 60f * mul * dt); Hunger.Value = h;
        // (2026-12-06: the well-fed heal and starvation's drain moved to the natural regeneration, PlayerRegen.cs RegenTick)
        _hungerT -= dt; if (_hungerT > 0) return; _hungerT = .5f;
        // hungry: natural regeneration runs slower (a debuff the stat pipeline reads, natRegenP; refreshed now and then, not every frame)
        bool hungry = h <= Hunger.F("hungry", 25);
        int idx = Buffs.FindIndex(b => b.id == HungerBuff);
        if (hungry && (idx < 0 || Buffs[idx].t < 10f))
        {
            if (idx >= 0) Buffs.RemoveAt(idx);
            Buffs.Add((HungerBuff, new Dictionary<string, float> { ["natRegenP"] = Hunger.F("hungryNatRegenP", -50) }, 30f)); Game.RecalcTree();
            if (!_hungerDebuff) Ui.Note(h <= 0 ? "You are starving: health and mana drain and nothing regenerates by itself. Eat something!" : "You are getting hungry: your natural regeneration slows. Eat something", new Color(1f, .75f, .45f));
            _hungerDebuff = true;
        }
        else if (!hungry && _hungerDebuff) { if (idx >= 0) Buffs.RemoveAt(idx); _hungerDebuff = false; Game.RecalcTree(); }
        _starveNoteT -= .5f;
        if (h <= 0 && _starveNoteT <= 0) { _starveNoteT = 20f; Ui.Note("Starving: health and mana are draining. Eat food from your pack (click it in Materials).", new Color(1f, .45f, .35f)); }
        // eating by itself when low (not mid-fight)
        _hungerEatT -= .5f;
        if (_hungerEatT <= 0 && !InCombat) { _hungerEatT = 3f; Hunger.AutoEat(); }
    }
}

public partial class HudCanvas
{
    /// <summary>The food meter in the status window (Hud.cs calls it beside MP and stamina): amber when fed, red when low, pulsing when starving.</summary>
    void HungerBar(Rect2 r, int fsz)
    {
        if (Hunger.Off || r.Size.X < 20) return;
        float f = Hunger.Frac, h = Hunger.Value; var (lbl, full, low) = Hunger.HudLook();
        var col = f > .25f ? full : low;
        if (h <= 0) col = low.Lerp(new Color(1, .3f, .2f), .5f + .5f * Mathf.Sin(Time.GetTicksMsec() / 180f));
        SlantBar(r, f, col, 4, 4);
        Txt(new Vector2(r.Position.X, r.Position.Y + r.Size.Y + fsz), h <= 0 ? StarveLabel : lbl + "  " + Hunger.State(h), fsz, f > .25f ? UiTheme.Dim : low.Lightened(.3f), HorizontalAlignment.Left, r.Size.X + 80);   // (starving: the HUD says what it does)
    }
    const string StarveLabel = "STARVING: HP / MP draining - eat!";
}
