using Godot;

namespace TwinRealms;

/// <summary>
/// A-16: a friend in an animal or spirit form. The pose packet's 40th number is the form's index in data/forms.json (0 = none,
/// Player.FormIndex); while it is set the friend's hero model is hidden and the form's creature model (an Enemy "PetBody", the same
/// body the friend sees on their own screen) stands in its place, turned the way they face and animated from how fast they move.
/// Soul Merge (PlayerPetMerge.cs): a number of SoulMerge.NetBase or more is the friend merged with their pet, NetBase + the species'
/// index (PetDb.MountIndex): their pet's body at merge size, and their trotting companion is hidden (it is inside them).
/// A new swing number in the packet (slot 38) makes the body strike.
/// </summary>
public partial class RemoteHero
{
    int _formIdx, _formSwing = -1; Node3D? _formHolder; Enemy? _formBody;
    void FormShow(int idx, Vector3 moved, float dt)
    {
        if (idx != _formIdx)
        {
            _formIdx = idx;
            if (_formHolder != null && IsInstanceValid(_formHolder)) _formHolder.QueueFree(); _formHolder = null; _formBody = null;
            string species = idx >= SoulMerge.NetBase ? PetDb.MountSpeciesAt(idx - SoulMerge.NetBase) : "";
            var f = idx >= SoulMerge.NetBase ? null : Forms.At(idx);
            if (species != "")
            {   // merged with their pet
                var col = new Color(.55f, .95f, .8f);
                _formHolder = new Node3D { Name = "FormBody", Scale = Vector3.One * SoulMerge.ScaleOf(species) }; AddChild(_formHolder);
                _formBody = new Enemy { Type = species, PetBody = true, Level = 1, AnyRealm = true }; _formHolder.AddChild(_formBody);
                if (Game.Set.OthersFx) { Fx.Ring(GlobalPosition, 3f, col, .5f); Vfx.Flash(GlobalPosition + Vector3.Up, col, 3f, 6f, .35f); Fx.Burst(GlobalPosition + Vector3.Up, col, 18, 4f, .6f, .12f, 1.3f, "twirl"); }
            }
            else if (f != null)
            {
                _formHolder = new Node3D { Name = "FormBody", Scale = Vector3.One * Mathf.Max(.1f, f.Scale) }; AddChild(_formHolder);
                _formBody = new Enemy { Type = f.Body, PetBody = true, Level = 1, AnyRealm = true }; _formHolder.AddChild(_formBody);
                if (f.Tint != "" || f.Glow) Callable.From(() => Tint(f)).CallDeferred();
                if (Game.Set.OthersFx) { Fx.Ring(GlobalPosition, 3f, f.Col, .5f); Vfx.Flash(GlobalPosition + Vector3.Up, f.Col, 3f, 6f, .35f); }
            }
            else if (Game.Set.OthersFx) Fx.Ring(GlobalPosition, 3f, new Color(.9f, .9f, 1f), .5f);
        }
        bool on = _formHolder != null && IsInstanceValid(_formHolder);
        if (_rig != null && IsInstanceValid(_rig) && _rig.Visible == on) _rig.Visible = !on;
        if (idx >= SoulMerge.NetBase && _pet != null && IsInstanceValid(_pet)) _pet.Visible = false;   // their companion is merged into them
        if (!on) return;
        _horse.Visible = false; _trail.Emit = false;
        _formHolder!.Visible = !Dead; _formHolder.Rotation = new Vector3(0, _yaw, 0);
        if (_formBody != null && IsInstanceValid(_formBody))
        {
            _formBody.PetVel = new Vector3(moved.X, 0, moved.Z) / Mathf.Max(dt, .001f) / Mathf.Max(.3f, _formHolder.Scale.X);
            int swing = _p != null && _p.Length > 38 ? (int)_p[38] : -1;
            if (_formSwing >= 0 && swing != _formSwing) _formBody.PetSwing(.18f);   // their form struck
            _formSwing = swing;
        }
    }
    void Tint(FormDef f)
    {
        if (_formBody == null || !IsInstanceValid(_formBody)) return;
        Color tint = f.Tint != "" && Color.HtmlIsValid(f.Tint) ? Color.FromHtml(f.Tint) : Colors.White;
        foreach (var n in _formBody.FindChildren("*", "MeshInstance3D", true, false))
        {
            if (n is not MeshInstance3D mi || mi.Mesh == null) continue;
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
            {
                if (mi.GetSurfaceOverrideMaterial(s) is not BaseMaterial3D m) continue;
                if (f.Tint != "") m.AlbedoColor *= tint;
                if (f.Glow) { m.EmissionEnabled = true; m.Emission = f.Col.Darkened(.15f); m.EmissionEnergyMultiplier = .9f; }
            }
        }
    }
}
