using System;
using UnityEngine;
#if FUSION_WEAVER && FUSION2
using Fusion;

/// <summary>Room metadata only. Physical anchor data is shared by Meta SSA.</summary>
[DisallowMultipleComponent]
public sealed class SharedColocationStateNetwork : NetworkBehaviour
{
    public static SharedColocationStateNetwork Instance { get; private set; }
    [Networked] public int Epoch { get; private set; }
    [Networked] public PlayerRef ColocationHost { get; private set; }
    [Networked] public NetworkBool Published { get; private set; }
    [Networked] public NetworkString<_64> GroupUuid { get; private set; }
    [Networked] public NetworkString<_64> AnchorUuid { get; private set; }
    [Networked] public Vector3 HostPosition { get; private set; }
    [Networked] public Quaternion HostRotation { get; private set; }
    [Networked, Capacity(8)] private NetworkDictionary<PlayerRef, int> ReadyEpochs => default;
    public bool Available => Object != null && Object.IsValid && Runner != null && Runner.IsRunning;

    public override void Spawned() { Instance = this; }
    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (Instance == this) Instance = null;
    }

    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority) return;
        if (ColocationHost != PlayerRef.None && !IsActive(ColocationHost))
        {
            Epoch++;
            ColocationHost = PlayerRef.None;
            Published = false;
            ReadyEpochs.Clear();
        }
        foreach (var entry in ReadyEpochs)
        {
            if (IsActive(entry.Key)) continue;
            ReadyEpochs.Remove(entry.Key);
            break;
        }
    }

    public bool IsActive(PlayerRef player)
    {
        if (!Available || player == PlayerRef.None) return false;
        foreach (PlayerRef active in Runner.ActivePlayers) if (active == player) return true;
        return false;
    }

    public bool IsPlayerReady(PlayerRef player)
    {
        return Available && Published && IsActive(ColocationHost) && IsActive(player)
            && ReadyEpochs.TryGet(player, out int epoch) && epoch == Epoch;
    }

    public void RequestHost() { if (Available) RPC_RequestHost(); }
    public void Publish(int epoch, Guid group, Guid anchor, Pose pose)
    {
        if (Available) RPC_Publish(epoch, group.ToString(), anchor.ToString(), pose.position, pose.rotation);
    }
    public void ReportReady(int epoch, bool ready)
    {
        if (Available) RPC_ReportReady(epoch, ready);
    }
    public void RestartHostEpoch() { if (Available) RPC_RestartHostEpoch(); }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    private void RPC_RequestHost(RpcInfo info = default)
    {
        if (!IsActive(info.Source) || !IsQuest(info.Source)) return;
        if (ColocationHost != PlayerRef.None && IsActive(ColocationHost)) return;
        Epoch++;
        ColocationHost = info.Source;
        Published = false;
        ReadyEpochs.Clear();
        Debug.Log("[SharedColocation] host=" + ColocationHost + " epoch=" + Epoch);
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    private void RPC_RestartHostEpoch(RpcInfo info = default)
    {
        if (info.Source != ColocationHost || !IsActive(info.Source)) return;
        Epoch++;
        Published = false;
        ReadyEpochs.Clear();
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    private void RPC_Publish(int epoch, string group, string anchor, Vector3 position, Quaternion rotation,
        RpcInfo info = default)
    {
        if (info.Source != ColocationHost || !IsActive(info.Source) || epoch != Epoch || Published
            || !ColocationProtocol.IsValidPayload(epoch, group, anchor, position, rotation)) return;
        GroupUuid = group;
        AnchorUuid = anchor;
        HostPosition = position;
        HostRotation = rotation;
        Published = true;
        ReadyEpochs.Clear();
    }

    [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
    private void RPC_ReportReady(int epoch, bool ready, RpcInfo info = default)
    {
        if (!IsActive(info.Source) || epoch != Epoch) return;
        if (ready && Published && IsActive(ColocationHost)) ReadyEpochs.Set(info.Source, epoch);
        else ReadyEpochs.Remove(info.Source);
    }

    private bool IsQuest(PlayerRef source)
    {
        foreach (NetworkUserAvatar avatar in FindObjectsOfType<NetworkUserAvatar>())
        {
            if (avatar.Object != null && avatar.Object.StateAuthority == source
                && (avatar.DeviceType == ShareDeviceType.QuestStandalone || avatar.DeviceType == ShareDeviceType.QuestLink))
                return true;
        }
        return false;
    }
}
#endif
