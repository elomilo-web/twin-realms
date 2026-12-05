using Godot;

namespace TwinRealms;

/// <summary>Multiplayer: the host cleaned up an ambusher (Threat.Vanish: idle too long, or every hero far off); every friend's copy puffs away too.</summary>
public partial class Net
{
    /// <summary>Host: this shared ambusher is gone for good.</summary>
    public void AmbushGone(int idx) { foreach (var id in Players.Keys) if (id != MyId) RpcId(id, MethodName.R_AmbushGone, idx); }
    [Rpc(MultiplayerApi.RpcMode.Authority)]
    void R_AmbushGone(int idx)
    {
        if (!World.NetExtra.TryGetValue(idx, out var e)) return;
        World.NetExtra.Remove(idx);
        if (IsInstanceValid(e)) Threat.Fade(e);
    }
}
