using Godot;

namespace TwinRealms;

/// <summary>
/// Placed things in a friend's world (PlacedItems.cs). The host keeps them in its own save; friends see what the host sends:
///   client -> host   R_PlacedUp(json)         "I set this down" (the client's pack is already paid)
///   host -> all      R_PlacedAdd(json)        it is there (the sender too: it appears for them from this)
///   host -> sender   R_PlacedNo(json, why)    refused: the client gets it back in the pack
///   client -> host   R_PlacedTake(id)         "I pick it up" (only its owner or the host may)
///   host -> taker    R_PlacedGive(json)       granted: the exact record back into their pack
///   host -> taker    R_PlacedTakeNo(id, why)  refused
///   host -> all      R_PlacedGone(id)         it is gone
///   host -> joiner   R_PlacedSync(json)       everything placed now (from R_Hello)
/// The online server takes none of this (placing is closed there).
/// </summary>
public partial class Net
{
    public void PlacedUp(string json) { if (Active && !_server) RpcId(1, MethodName.R_PlacedUp, json); }
    public void PlacedTakeAsk(string id) { if (Active && !_server) RpcId(1, MethodName.R_PlacedTake, id); }
    /// <summary>Host: a placed thing appeared; everyone but `except` is told.</summary>
    public void PlacedBroadcast(string json, long except = 0)
    {
        if (!_server || !Active || Dedicated) return;
        foreach (var p in Players.Keys) if (p != MyId && p != except) RpcId(p, MethodName.R_PlacedAdd, json);
    }
    public void PlacedGoneBroadcast(string id, long except = 0)
    {
        if (!_server || !Active || Dedicated) return;
        foreach (var p in Players.Keys) if (p != MyId && p != except) RpcId(p, MethodName.R_PlacedGone, id);
    }
    /// <summary>Host: a friend got in; send what is placed now.</summary>
    public void SendPlacedSync(long peer) { if (_server && !Dedicated) RpcId(peer, MethodName.R_PlacedSync, PlacedItems.SyncJson()); }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PlacedUp(string json)
    {
        if (!_server) return; long s = Multiplayer.GetRemoteSenderId();
        if (Dedicated) { RpcId(s, MethodName.R_PlacedNo, json, "Setting things down is not open on the online server yet"); return; }
        if (!Players.ContainsKey(s)) return;
        string? why = PlacedItems.HostAccept(json, NameOf(s), out var rec);
        if (why != null || rec == null) { RpcId(s, MethodName.R_PlacedNo, json, why ?? ""); return; }
        PlacedBroadcast(ToJson(rec)); Count("placed");
    }
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PlacedTake(string id)
    {
        if (!_server || Dedicated) return; long s = Multiplayer.GetRemoteSenderId(); if (!Players.ContainsKey(s)) return;
        var rec = PlacedItems.HostTake(id, NameOf(s), out string why);
        if (rec == null) { RpcId(s, MethodName.R_PlacedTakeNo, id, why); return; }
        RpcId(s, MethodName.R_PlacedGive, ToJson(rec)); PlacedGoneBroadcast(id, s);
    }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PlacedAdd(string json) { if (!_server) PlacedItems.RemoteAdd(json); }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PlacedGone(string id) { if (!_server) PlacedItems.RemoteGone(id); }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PlacedSync(string json) { if (!_server) PlacedItems.RemoteSync(json); }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PlacedNo(string json, string why) { if (!_server) PlacedItems.RemoteRefused(json, why); }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PlacedGive(string json) { if (!_server) PlacedItems.RemoteGiven(json); }
    [Rpc(MultiplayerApi.RpcMode.Authority, TransferMode = MultiplayerPeer.TransferModeEnum.Reliable)]
    void R_PlacedTakeNo(string id, string why) { if (!_server) PlacedItems.RemoteTakeRefused(id, why); }
}
