using Godot;

namespace TwinRealms;

/// <summary>
/// Spell channelling seen by every player in the zone (PlayerChannel.cs): a friend's hero gathers energy, rises and levitates, the script
/// writes itself and the circles turn (ChannelFx on their RemoteHero), and the release and every terrain blast shake everyone near it.
/// Begin, tier-up, release, cancel and the blessing are reliable; progress (about 8 a second) and impacts are unreliable on channel 5,
/// like the other effects (NetFx.cs). Added with protocol 20.
/// </summary>
public partial class Net
{
    /// <summary>A message about a zone we can see: the same zone, and not a private dungeon or the arena (as NetFx).</summary>
    static bool ChanSees(int zone) => zone == MyZone && (zone == 0 || zone >= 1000) && Player.Instance != null;
    RemoteHero? ChanHero() => Heroes.TryGetValue(Sender, out var h) && IsInstanceValid(h) && h.Visible ? h : null;

    /// <summary>We started channelling a spell.</summary>
    public void ChanBegin(string skill, string type) { if (Active) Rpc(MethodName.R_ChBegin, skill, type, MyZone); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer)]
    void R_ChBegin(string skill, string type, int zone)
    {
        if (!ChanSees(zone) || ChanHero() is not { } h) return;
        h.ChannelOn(true); ChannelFx.Begin(h, skill, type, Dmg.TypeColor(type), false); Count("channelIn");
    }
    /// <summary>Where our channel is: fraction, tier, target, and how high the hero floats.</summary>
    public void ChanProgress(string skill, string type, float frac, int tier, Vector3 target, bool has, float lift) { if (Active) Rpc(MethodName.R_ChProgress, skill, type, frac, tier, target, has, lift, MyZone); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable, TransferChannel = 5)]
    void R_ChProgress(string skill, string type, float frac, int tier, Vector3 target, bool has, float lift, int zone)
    {
        if (!ChanSees(zone) || ChanHero() is not { } h) return;
        if (!h.Channelling) ChannelFx.Begin(h, skill, type, Dmg.TypeColor(type), false);   // they came into view (or the begin was missed) mid-channel
        h.ChannelOn(true, lift); ChannelFx.Progress(h, Mathf.Clamp(frac, 0, 1), Mathf.Clamp(tier, 0, 3), target, has);
    }
    /// <summary>Our channel reached a tier (1, 2, 3 = full).</summary>
    public void ChanTier(int tier) { if (Active) Rpc(MethodName.R_ChTier, tier, MyZone); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer)]
    void R_ChTier(int tier, int zone) { if (ChanSees(zone) && ChanHero() is { } h) ChannelFx.TierUp(h, Mathf.Clamp(tier, 1, 3)); }
    /// <summary>Our spell went off at this tier and power (0..1).</summary>
    public void ChanRelease(int tier, Vector3 target, bool has, float power) { if (Active) Rpc(MethodName.R_ChRelease, tier, target, has, power, MyZone); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer)]
    void R_ChRelease(int tier, Vector3 target, bool has, float power, int zone)
    {
        var h = ChanHero(); if (h != null) h.ChannelOn(false);   // they come down even if they moved out of our zone
        if (!ChanSees(zone) || h == null) return;
        ChannelFx.Release(h, Mathf.Clamp(tier, 0, 3), target, has, Mathf.Clamp(power, 0, 1));
    }
    /// <summary>Our channel broke (or was let go before it began): it fizzles for everyone.</summary>
    public void ChanCancel() { if (Active) Rpc(MethodName.R_ChCancel); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer)]
    void R_ChCancel() { if (ChanHero() is { } h) { bool was = h.Channelling; h.ChannelOn(false); if (was && Player.Instance != null) ChannelFx.Cancel(h); } }
    /// <summary>A full-channel blast landed: the impact frame and shake for everyone near it (the blocks themselves sync as block edits).</summary>
    public void ChanImpact(Vector3 pos, float r, Color col) { if (Active) Rpc(MethodName.R_ChImpact, pos, r, col, MyZone); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable, TransferChannel = 5)]
    void R_ChImpact(Vector3 pos, float r, Color col, int zone)
    {
        if (!ChanSees(zone) || Player.Instance!.GlobalPosition.DistanceTo(pos) > 160f) return;
        ChannelFx.Impact(pos, Mathf.Clamp(r, 0, 12), col); Count("channelImpactIn");
    }
    /// <summary>Font of Life: bless a party member (their game applies the buff to their own hero).</summary>
    public void ChanBless(long peer, float dur) { if (Active && peer != MyId) RpcId(peer, MethodName.R_ChBless, dur); }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer)]
    void R_ChBless(float dur) { if (SameParty(MyId, Sender)) Player.Instance?.Bless(Mathf.Clamp(dur, 0, 120), NameOf(Sender)); }
}

/// <summary>A friend channelling a spell: their hero levitates (lifted by the height their game sends) and plays the "levitate" clip.</summary>
public partial class RemoteHero
{
    float _chLift, _chGoal, _chSeen; bool _chOn;
    /// <summary>True while this friend channels a spell (NetChannel.cs).</summary>
    public bool Channelling => _chOn;
    /// <summary>Their channel started, went on (lift = metres above the ground) or ended.</summary>
    public void ChannelOn(bool on, float lift = -1)
    {
        _chOn = on; _chSeen = World.Clock; if (lift >= 0) _chGoal = Mathf.Clamp(lift, 0, 3f); if (!on) _chGoal = 0;
    }
    /// <summary>Called from AnimateAvatar each frame: eases the model up or down, plays the levitate clip while they channel. True = the clip is set.</summary>
    bool ChannelShow(Avatar a, float dt)
    {
        // a lost release (they left, the packet dropped): give up after 2 s without word
        if (_chOn && World.Clock - _chSeen > 2f) { _chOn = false; _chGoal = 0; if (Player.Instance != null) ChannelFx.Cancel(this); }
        _chLift = Mathf.Lerp(_chLift, _chOn ? _chGoal : 0, 1f - Mathf.Exp(-6f * dt));
        if (_chLift > .002f) _rig.Position += Vector3.Up * _chLift;
        if (!_chOn) return false;
        a.Play(_chLift > .05f && a.HasClip("levitate") ? "levitate" : "channel", .25f);
        return true;
    }
}
