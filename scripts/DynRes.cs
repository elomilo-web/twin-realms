using Godot;

namespace TwinRealms;

/// <summary>
/// Dynamic resolution (Settings > Display, Settings.DynRes; knobs in data/perf.json "dynres"): while the frame rate stays under the target
/// the 3D resolution steps down (upscaled by AMD FSR, menus and text stay sharp), and once there is room again it steps back up to the
/// chosen 3D resolution. Steps are spaced out (each change reallocates the render buffers: a small hitch), so it rides out a busy fight
/// rather than chasing every frame.
/// </summary>
public partial class DynRes : Node
{
    float _ms = 16.7f, _lowT, _highT, _cool; float _scale = 1f; bool _was;
    /// <summary>The 3D resolution the helper runs at now (1 = the chosen one).</summary>
    public static float Now { get; private set; } = 1f;

    public override void _Ready() { ProcessMode = ProcessModeEnum.Always; ProcessPriority = int.MaxValue - 1; }

    public override void _Process(double delta)
    {
        var s = Game.Set; float want = s.RenderScale;
        if (!s.DynRes || Game.Background) { if (_was) { _was = false; Set(want); } return; }
        if (!_was) { _was = true; _scale = want; _lowT = _highT = 0; }
        float dt = (float)delta; _ms = Mathf.Lerp(_ms, dt * 1000f, 1f - Mathf.Exp(-dt * 4f));   // smoothed frame time (~.25 s)
        if ((_cool -= dt) > 0) return;
        float target = PerfCfg.F("dynres.targetFps", 60f), min = PerfCfg.F("dynres.min", .6f), step = PerfCfg.F("dynres.step", .1f);
        float fps = 1000f / Mathf.Max(.1f, _ms);
        _lowT = fps < target ? _lowT + dt : 0; _highT = fps > target * PerfCfg.F("dynres.upMargin", 1.3f) ? _highT + dt : 0;
        if (_lowT > PerfCfg.F("dynres.downAfter", .75f) && _scale > min + .001f) Set(Mathf.Max(min, _scale - step));
        else if (_highT > PerfCfg.F("dynres.upAfter", 3f) && _scale < want - .001f) Set(Mathf.Min(want, _scale + step));
        else if (_scale > want) Set(want);   // the player lowered the 3D resolution meanwhile
    }

    void Set(float k)
    {
        _scale = k; _lowT = _highT = 0; _cool = PerfCfg.F("dynres.settle", 1f);
        var root = GetTree().Root; Now = k / Mathf.Max(.01f, Game.Set.RenderScale);
        if (Mathf.Abs(root.Scaling3DScale - k) < .001f) return;
        root.Scaling3DScale = k;
        root.Scaling3DMode = k > .99f ? Viewport.Scaling3DModeEnum.Bilinear : Game.Set.Quality >= 2 ? Viewport.Scaling3DModeEnum.Fsr2 : Viewport.Scaling3DModeEnum.Fsr;
        World.I?.ApplyQuality();   // (anti-aliasing follows: FSR 2 replaces TAA and MSAA)
    }
}
