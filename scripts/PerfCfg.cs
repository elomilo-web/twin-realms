using System.Collections.Generic;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The run-time performance knobs (data/perf.json, every one explained by the _help beside it): PerfCfg.F("enemies.lodEvery", 3) reads a
/// dotted path with the old behaviour's value as the default, cached after the first read (hot paths call these every tick).
/// </summary>
public static class PerfCfg
{
    static readonly Dictionary<string, float> _c = new(); static JsonDocument? _doc;
    public static float F(string path, float d)
    {
        if (_c.TryGetValue(path, out var v)) return v;
        _doc ??= JsonUtil.Load("res://data/perf.json");
        var e = _doc.RootElement; bool ok = true;
        foreach (var part in path.Split('.')) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part, out e)) { ok = false; break; } }
        v = ok && e.ValueKind == JsonValueKind.Number ? e.GetSingle() : ok && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? (e.GetBoolean() ? 1 : 0) : d;
        _c[path] = v; return v;
    }
    public static bool On(string path, bool d = true) => F(path, d ? 1 : 0) > 0;
    /// <summary>World Lab / dev: forget the cached values (the file is read again on the next ask).</summary>
    public static void Reload() { _c.Clear(); _doc?.Dispose(); _doc = null; }
}
