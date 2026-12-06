using Godot;

namespace TwinRealms;

/// <summary>
/// A friend's corgi companion (2026-12-06, PeerInfo.Corgi "name|form", CorgiWorld.NetSig): its body trotting at their heel like a pet
/// (RemoteHero.PetFollow), or, while they wear its shape ("|1"), drawn in their place with their hero hidden. Pure looks: it never
/// takes part in anything on this game.
/// </summary>
public partial class RemoteHero
{
    string _corgiSig = ""; Node3D? _corgi; CreatureModel? _corgiBody; Label3D? _corgiTag; float _corgiYaw; bool _corgiForm;
    Vector3 _corgiLast;

    void CorgiSet(string sig)
    {
        if (sig == _corgiSig) return; _corgiSig = sig;
        var parts = sig.Split('|'); bool form = parts.Length > 1 && parts[1] == "1";
        if (sig == "") { if (_corgi != null && IsInstanceValid(_corgi)) _corgi.QueueFree(); _corgi = null; _corgiBody = null; _corgiForm = false; return; }
        if (_corgi == null || !IsInstanceValid(_corgi))
        {
            _corgi = new Node3D { Name = "FriendCorgi", TopLevel = true }; AddChild(_corgi); _corgi.GlobalPosition = GlobalPosition + Basis.Z * 1.5f;
            _corgiBody = CreatureModel.Make("corgi", CorgiWorld.Height); if (_corgiBody != null) _corgi.AddChild(_corgiBody);
            _corgiTag = new Label3D { FontSize = 22, OutlineSize = 5, PixelSize = .005f, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Modulate = new Color(1f, .8f, .9f), VisibilityRangeEnd = 30, Position = new Vector3(0, CorgiWorld.Height + .3f, 0) };
            _corgi.AddChild(_corgiTag); _corgiLast = _corgi.GlobalPosition;
        }
        if (_corgiTag != null) _corgiTag.Text = parts[0];
        _corgiForm = form;
        if (_corgiBody != null) _corgiBody.Scale = Vector3.One * _corgiBody.K * (form ? CorgiWorld.F("form", "height", .62f) / Mathf.Max(.1f, CorgiWorld.Height) : 1f);
    }

    void CorgiFollow(float dt)
    {
        if (_corgi == null || !IsInstanceValid(_corgi)) return;
        bool show = Visible && !(Dead && !_corgiForm);
        if (_corgi.Visible != show) _corgi.Visible = show;
        if (!show) return;
        var f = new Vector3(-Mathf.Sin(_yaw), 0, -Mathf.Cos(_yaw));
        if (_corgiForm)
        {   // they are the corgi: drawn where their hero is, facing their way
            _corgi.GlobalPosition = GlobalPosition; _corgi.Rotation = new Vector3(0, _yaw, 0);
            if (_corgiTag != null) _corgiTag.Visible = false;
        }
        else
        {
            if (_corgiTag != null && !_corgiTag.Visible) _corgiTag.Visible = true;
            var side = f.Cross(Vector3.Up) * ((Peer & 1) == 0 ? -1 : 1);
            var goal = GlobalPosition - f * 2.2f + side * 1.2f; goal.Y = World.GroundAt(goal.X, goal.Z);
            if (Mathf.Abs(goal.Y - GlobalPosition.Y) > 3f) goal.Y = GlobalPosition.Y;
            var at = _corgi.GlobalPosition; var to = goal - at; float dist = new Vector2(to.X, to.Z).Length();
            if (dist > 25f) { _corgi.GlobalPosition = goal; _corgiLast = goal; return; }
            float sp = dist > .6f ? Mathf.Min(dist * 3f, 10f) : 0;
            var mv = dist > .01f ? new Vector3(to.X, 0, to.Z) / dist * sp : Vector3.Zero;
            _corgi.GlobalPosition = new Vector3(at.X + mv.X * dt, Mathf.Lerp(at.Y, goal.Y, 1f - Mathf.Exp(-10f * dt)), at.Z + mv.Z * dt);
            var face = sp > .1f ? mv : f; _corgiYaw = Mathf.LerpAngle(_corgiYaw, Util.YawTo(face.X, face.Z), 1f - Mathf.Exp(-8f * dt));
            _corgi.Rotation = new Vector3(0, _corgiYaw, 0);
        }
        if (_corgiBody != null)
        {
            var p = _corgi.GlobalPosition; _corgiBody.Speed = new Vector2(p.X - _corgiLast.X, p.Z - _corgiLast.Z).Length() / Mathf.Max(dt, .001f);
            _corgiBody.Airborne = _corgiForm && p.Y - World.GroundAt(p.X, p.Z) > .8f; _corgiLast = p;
        }
    }
    /// <summary>Their hero is hidden while they wear the corgi's shape (RemoteHeroForm keeps the rig's visibility).</summary>
    bool CorgiHidesRig => _corgiForm && _corgi != null && IsInstanceValid(_corgi);
}
