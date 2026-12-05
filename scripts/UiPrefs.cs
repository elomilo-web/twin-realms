using System;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Small menu choices that are remembered between sessions (user://ui_prefs.json, separate from settings.json so the settings
/// format is untouched): the crafting lists' "Only craftable" switch. Loaded on first use, saved on every change.
/// </summary>
public static class UiPrefs
{
    const string Path = "user://ui_prefs.json";
    static bool _loaded, _craftableOnly;

    /// <summary>Crafting lists (station recipe book, cooking) hide recipes the hero cannot make right now.</summary>
    public static bool CraftableOnly
    {
        get { Load(); return _craftableOnly; }
        set { Load(); if (_craftableOnly == value) return; _craftableOnly = value; Save(); }
    }

    static void Load()
    {
        if (_loaded) return; _loaded = true;
        try
        {
            if (!FileAccess.FileExists(Path)) return;
            using var f = FileAccess.Open(Path, FileAccess.ModeFlags.Read); if (f == null) return;
            using var doc = JsonDocument.Parse(f.GetAsText());
            if (doc.RootElement.TryGetProperty("craftableOnly", out var c)) _craftableOnly = c.ValueKind == JsonValueKind.True;
        }
        catch (Exception e) { GD.PushWarning("[UI] ui_prefs.json not readable: " + e.Message); }
    }
    static void Save()
    {
        try
        {
            using var f = FileAccess.Open(Path, FileAccess.ModeFlags.Write); if (f == null) return;
            f.StoreString(JsonSerializer.Serialize(new { craftableOnly = _craftableOnly }));
        }
        catch (Exception e) { GD.PushWarning("[UI] ui_prefs.json not saved: " + e.Message); }
    }
}
