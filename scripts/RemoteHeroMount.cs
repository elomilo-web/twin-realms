using Godot;

namespace TwinRealms;

/// <summary>
/// A friend's mount (A-19): pose slot 30 is 0 on foot, 1 the plain horse, 2 a boat, 10 + species number (PetDb.MountIndex) when they
/// ride a creature: the bought horse's model or any captured creature. We draw that species' body under them seated the same way their
/// own game does (MountSeat, Shapeshift.cs: saddle, piggy-back, shoulders, top or back), and shrink the friend on a short creature.
/// </summary>
public partial class RemoteHero
{
    float _mountCode, _mountShown = -1, _mountY = .9f; Node3D? _mountHolder; Enemy? _mountBody; Vector3 _mountLast;
    Vector3 _riderBase = Vector3.One; bool _riderScaled;

    void MountShow(float dt)
    {
        if (_mountCode != _mountShown)
        {
            _mountShown = _mountCode;
            if (_mountHolder != null && IsInstanceValid(_mountHolder)) _mountHolder.QueueFree(); _mountHolder = null; _mountBody = null; _mountY = .9f;
            if (_riderScaled && _rig != null && IsInstanceValid(_rig)) { _rig.Scale = _riderBase; _riderScaled = false; }
            string species = _mountCode >= 9.5f ? PetDb.MountSpeciesAt(Mathf.RoundToInt(_mountCode) - 10) : "";
            foreach (var c in _horse.GetChildren()) if (c is MeshInstance3D mi) mi.Visible = species == "";
            if (species != "" && EnemyDb.Has(species))
            {
                _mountHolder = new Node3D(); _horse.AddChild(_mountHolder);
                _mountBody = Enemy.MakeBody(species); _mountHolder.AddChild(_mountBody);
                float rs = MountSeat.RiderScale(species);
                _mountY = MountSeat.Place(_mountBody, species, _mountHolder) - MountSeat.HipH * rs * Player.HeroScale;   // (their pose packet carries the seat height itself)
                if (rs < .999f && _rig != null && IsInstanceValid(_rig)) { _riderBase = _rig.Scale; _rig.Scale = _riderBase * rs; _riderScaled = true; }
            }
        }
        if (_mountBody != null && _mountHolder != null && IsInstanceValid(_mountBody))
        {
            var v = (GlobalPosition - _mountLast) / Mathf.Max(dt, .001f); _mountLast = GlobalPosition;
            _mountBody.PetVel = new Vector3(v.X, 0, v.Z) / Mathf.Max(.3f, _mountHolder.Scale.X);
            _mountBody.PetAir = Shapeshift.Flies(_mountBody.Type) && GlobalPosition.Y > World.GroundAt(GlobalPosition.X, GlobalPosition.Z) + 2.5f;
        }
    }
}
