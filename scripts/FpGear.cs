using Godot;

namespace TwinRealms;

/// <summary>
/// First person (CameraRig.FirstPerson): the held weapon and shield are not drawn while the hero only stands or walks; they pop into
/// view when a swing, a block, a cast, a skill or a bow draw starts and go again game.fpGear.after seconds after it ends
/// (data/tuning.json game.fpGear). Hidden = their meshes move to CameraRig.HeadLayer, which the first-person camera culls, so their
/// shadows stay and every other camera still sees them. A build tool or fishing rod in the hand is never hidden.
/// Called every frame by the local hero's HeadLook (Avatar.cs).
/// </summary>
public static class FpGear
{
    static float _showT, _reT; static bool _hidden; static ulong _av;
    static readonly StringName Meta = "fpGearLayers";

    /// <summary>True while hiding is wanted at all (game.fpGear.hide).</summary>
    public static bool On => Tune.F("fpGear.hide", 1f) > 0;
    /// <summary>A tool or rod is in the right hand instead of the weapon (build mode, fishing).</summary>
    public static bool ToolHeld(Avatar av) => av.SlotNodes("tool").Count > 0;

    /// <summary>One frame for the local hero's body. Returns true when the weapon and shield are drawn in this view.</summary>
    public static bool Tick(Avatar av, bool fp, float dt)
    {
        var me = Player.Instance;
        bool act = me != null && (me.Busy || me.Attacking || me.Blocking || me.Casting || av.Busy
                                  || (!Player.BuildMode && (Input.IsActionPressed(Inputs.Attack) || Input.IsActionPressed(Inputs.Heavy) || Input.IsActionPressed(Inputs.Guard))));
        if (act) _showT = Mathf.Max(.01f, Tune.F("fpGear.after", .45f)); else _showT = Mathf.Max(0, _showT - dt);
        bool hide = fp && On && _showT <= 0 && !ToolHeld(av);
        ulong id = av.GetInstanceId(); _reT -= dt;
        // re-applied now and then while hidden: a re-dress (new gear) makes new meshes
        if (hide != _hidden || id != _av || (hide && _reT <= 0)) { _reT = .3f; _av = id; _hidden = hide; Apply(av, hide); }
        return !hide;
    }

    static void Apply(Avatar av, bool hide)
    {
        foreach (var s in new[] { "weapon", "shield" })
            foreach (var n in av.SlotNodes(s)) if (GodotObject.IsInstanceValid(n)) Walk(n, hide);
    }
    static void Walk(Node n, bool hide)
    {
        if (n is VisualInstance3D v)
        {
            if (hide) { if (!v.HasMeta(Meta)) v.SetMeta(Meta, (long)v.Layers); v.Layers = CameraRig.HeadLayer; }
            else if (v.HasMeta(Meta)) { v.Layers = (uint)(long)v.GetMeta(Meta); v.RemoveMeta(Meta); }
        }
        foreach (var c in n.GetChildren()) Walk(c, hide);
    }
}
