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
            string shape = idx >= Shapeshift.NetBase ? PetDb.MountSpeciesAt(idx - Shapeshift.NetBase) : "";
            string species = idx >= SoulMerge.NetBase && idx < Shapeshift.NetBase ? PetDb.MountSpeciesAt(idx - SoulMerge.NetBase) : "";
            var f = idx >= SoulMerge.NetBase ? null : Forms.At(idx);
            string tagName = ""; float tagH = 0;
            if (shape != "" && EnemyDb.Has(shape))
            {   // a shapeshift (Shapeshift.cs): the creature at its own size
                var col = new Color(.95f, .8f, .55f); float sc = Shapeshift.ScaleOf(shape);
                _formHolder = new Node3D { Name = "FormBody", Scale = Vector3.One * sc }; AddChild(_formHolder);
                _formBody = new Enemy { Type = shape, PetBody = true, Level = 1, AnyRealm = true }; _formHolder.AddChild(_formBody);
                tagName = PetDb.Species(shape).Name; tagH = PetDb.Species(shape).NaturalH * sc;
                if (Game.Set.OthersFx) { Fx.Ring(GlobalPosition, 3f, col, .5f); Vfx.Flash(GlobalPosition + Vector3.Up, col, 3f, 6f, .35f); Fx.Burst(GlobalPosition + Vector3.Up, col, 18, 4f, .6f, .12f, 1.3f, "twirl"); }
            }
            else if (species != "")
            {   // merged with their pet
                var col = new Color(.55f, .95f, .8f);
                _formHolder = new Node3D { Name = "FormBody", Scale = Vector3.One * SoulMerge.ScaleOf(species) }; AddChild(_formHolder);
                _formBody = new Enemy { Type = species, PetBody = true, Level = 1, AnyRealm = true }; _formHolder.AddChild(_formBody);
                tagName = "Soul Merge: " + PetDb.Species(species).Name; tagH = PetDb.Species(species).NaturalH * _formHolder.Scale.X;
                if (Game.Set.OthersFx) { Fx.Ring(GlobalPosition, 3f, col, .5f); Vfx.Flash(GlobalPosition + Vector3.Up, col, 3f, 6f, .35f); Fx.Burst(GlobalPosition + Vector3.Up, col, 18, 4f, .6f, .12f, 1.3f, "twirl"); }
            }
            else if (f != null)
            {
                _formHolder = new Node3D { Name = "FormBody", Scale = Vector3.One * Mathf.Max(.1f, f.Scale) }; AddChild(_formHolder);
                _formBody = new Enemy { Type = f.Body, PetBody = true, Level = 1, AnyRealm = true }; _formHolder.AddChild(_formBody);
                tagName = f.Name + " form"; tagH = PetDb.Species(f.Body).NaturalH * _formHolder.Scale.X;
                if (f.Tint != "" || f.Glow) Callable.From(() => Tint(f)).CallDeferred();
                if (Game.Set.OthersFx) { Fx.Ring(GlobalPosition, 3f, f.Col, .5f); Vfx.Flash(GlobalPosition + Vector3.Up, f.Col, 3f, 6f, .35f); }
            }
            else if (Game.Set.OthersFx) Fx.Ring(GlobalPosition, 3f, new Color(.9f, .9f, 1f), .5f);
            FormTag(tagName, tagH);   // the name plate says what they are, above the body
        }
        bool on = _formHolder != null && IsInstanceValid(_formHolder);
        if (_rig != null && IsInstanceValid(_rig) && _rig.Visible == (on || CorgiHidesRig)) _rig.Visible = !(on || CorgiHidesRig);   // (a corgi form hides them too: RemoteHeroCorgi.cs)
        if (idx >= SoulMerge.NetBase && idx < Shapeshift.NetBase && _pet != null && IsInstanceValid(_pet)) _pet.Visible = false;   // their companion is merged into them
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
    // ---- the name plate while in a form: "Name  Lv 12" and the form on a second line, lifted over a tall body
    string _tagBase = "", _formTagName = ""; float _formTagH, _tagY0 = 2.35f;
    void FormTag(string name, float h)
    {
        if (_formTagName == "" && name == "") return;
        if (_formTagName == "") _tagY0 = _tag.Position.Y;   // the plain height, to come back to
        _formTagName = name; _formTagH = h;
        _tag.Position = new Vector3(0, name != "" ? Mathf.Max(h + .4f, .9f) : _tagY0, 0);
        FormTagApply();
    }
    /// <summary>The form's line under the name line (RemoteHero.Refresh calls it with each new name line).</summary>
    void FormTagApply(string? baseLine = null)
    {
        if (baseLine != null) _tagBase = baseLine; else if (_tagBase == "") _tagBase = _tag.Text;
        _tag.Text = _formTagName == "" ? _tagBase : _tagBase + "\n" + _formTagName;
    }
    void Tint(FormDef f)
    {
        if (_formBody == null || !IsInstanceValid(_formBody)) return;
        Color tint = f.Tint != "" && Color.HtmlIsValid(f.Tint) ? Color.FromHtml(f.Tint) : Colors.White;
        // shared materials (MatCache): tinted variants swapped in, never the shared ones changed
        _formBody.FormRecolour(f.Tint != "" ? tint : null, f.Glow ? f.Col.Darkened(.15f) : null);
    }
}
