using UnityEngine;

#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

/// <summary>Room-global state only. This component belongs on the dedicated scene NetworkObject.</summary>
[DisallowMultipleComponent]
public sealed class SharedTeamControlStateNetwork :
#if FUSION_WEAVER && FUSION2
    NetworkBehaviour
#else
    MonoBehaviour
#endif
{
    public static SharedTeamControlStateNetwork Instance { get; private set; }
    [SerializeField] private bool enableEventLogs = true;
    private int lastObservedSequence = -1;
    private long lastObservedTimestamp = -1;

#if FUSION_WEAVER && FUSION2
    [Networked] public int TargetIdValue { get; private set; }
    [Networked] public int OwnerTypeValue { get; private set; }
    [Networked] public int OwnerIdValue { get; private set; }
    [Networked] public int TaskPhaseValue { get; private set; }
    [Networked] public int SequenceValue { get; private set; }
    [Networked] public long SharedTimestampValue { get; private set; }
    [Networked] private int SemanticCommitSequenceValue { get; set; }
    [Networked] private int SemanticEventTypeValue { get; set; }
    [Networked] private int SemanticFromPhaseValue { get; set; }
    [Networked] private int SemanticPreviousOwnerTypeValue { get; set; }
    [Networked] private int SemanticPreviousOwnerIdValue { get; set; }
    [Networked] private NetworkString<_128> SemanticCoordinationSessionValue { get; set; }
    [Networked] private NetworkString<_64> SemanticTargetSourceValue { get; set; }
    [Networked] private NetworkString<_128> SemanticTargetSessionValue { get; set; }
    [Networked] private ulong SemanticTargetObjectValue { get; set; }

    public override void Spawned()
    {
        Instance = this;
        if (HasStateAuthority && SequenceValue == 0)
        {
            TargetIdValue = -1;
            OwnerTypeValue = (int)SharedControlOwnerType.None;
            OwnerIdValue = -1;
            TaskPhaseValue = (int)TaskPhase.Independent;
            SharedTimestampValue = CurrentSharedTimestamp();
        }
    }

    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        if (Instance == this) Instance = null;
    }

    public override void FixedUpdateNetwork()
    {
        if (SequenceValue == lastObservedSequence) return;
        if (SequenceValue < lastObservedSequence || SharedTimestampValue < lastObservedTimestamp)
            Debug.LogError("[SharedTeamState] non-monotonic control state sequence=" + SequenceValue
                + " previousSequence=" + lastObservedSequence + " timestamp=" + SharedTimestampValue
                + " previousTimestamp=" + lastObservedTimestamp);
        lastObservedSequence = SequenceValue;
        lastObservedTimestamp = SharedTimestampValue;
    }

    // Evaluation traffic is opt-in and never mutates the shared control state.
    public void SendEvaluationPing(int requestId)
    {
        if (SharedMREvaluationProbe.Active == null || Object == null || Runner == null
            || !Runner.IsRunning) return;
        RPC_EvaluationPing(Runner.LocalPlayer, requestId);
    }

    [Rpc(RpcSources.All, RpcTargets.All, HostMode = RpcHostMode.SourceIsHostPlayer)]
    private void RPC_EvaluationPing(PlayerRef requester, int requestId, RpcInfo info = default)
    {
        if (SharedMREvaluationProbe.Active == null || Runner == null
            || Runner.LocalPlayer == requester) return;
        RPC_EvaluationAck(requester, Runner.LocalPlayer, requestId);
    }

    [Rpc(RpcSources.All, RpcTargets.All, HostMode = RpcHostMode.SourceIsHostPlayer)]
    private void RPC_EvaluationAck(PlayerRef requester, PlayerRef responder,
        int requestId, RpcInfo info = default)
    {
        if (SharedMREvaluationProbe.Active == null || Runner == null
            || Runner.LocalPlayer != requester || info.Source != responder) return;
        SharedMREvaluationProbe.Active.RecordPingAck(responder.PlayerId, requestId);
    }

    public bool TrySetTarget(int targetId) => TrySetControl(targetId, null, null);
    public bool TrySetOwnership(SharedControlOwnerType ownerType, int ownerId)
    {
        if (ManualHandoverSessionNetwork.TryRead(out _)
            && (TaskPhaseValue == (int)TaskPhase.Transfer
                || TaskPhaseValue == (int)TaskPhase.Released)) return false;
        return TrySetControl(null, ownerType, ownerId);
    }

    public bool TryRequestTaskPhaseTransition(
        TaskPhase requested,
        CoordinationInputSnapshot inputs,
        out AuthoritativeTransitionRejection rejection)
    {
        bool runnerAvailable = Runner != null;
        bool hasStateAuthority = runnerAvailable && HasStateAuthority;
        if (!runnerAvailable)
        {
            rejection = new AuthoritativeTransitionRejection(
                AuthoritativeTransitionRejectionKind.RunnerUnavailable);
            return false;
        }
        if (!hasStateAuthority)
        {
            rejection = new AuthoritativeTransitionRejection(
                AuthoritativeTransitionRejectionKind.NoStateAuthority);
            return false;
        }
        if (ManualHandoverSessionNetwork.TryRead(out _)
            && (TaskPhaseValue == (int)TaskPhase.Ready
                || TaskPhaseValue == (int)TaskPhase.Transfer
                || TaskPhaseValue == (int)TaskPhase.Released))
        {
            rejection = new AuthoritativeTransitionRejection(
                AuthoritativeTransitionRejectionKind.FsmRejected,
                TaskPhaseValue == (int)TaskPhase.Ready
                    ? CoordinationTransitionRejectionReason.TransferConditionNotMet
                    : TaskPhaseValue == (int)TaskPhase.Transfer
                        ? CoordinationTransitionRejectionReason.ReleaseConditionNotMet
                        : CoordinationTransitionRejectionReason.CompletionConditionNotMet);
            return false;
        }
        if (!AuthoritativeTaskPhaseTransition.TryEvaluate(
                runnerAvailable,
                hasStateAuthority,
                TaskPhaseValue,
                requested,
                inputs,
                out int nextNetworkValue,
                out rejection))
            return false;

        TaskPhaseValue = nextNetworkValue;
        AdvanceVersion();
        LogControlUpdate();
        return true;
    }

    public bool TryCommitTransfer(ManualHandoverConditionSnapshot evidence,
        out ManualHandoverCommitRejection rejection,
        out ManualHandoverConditionResult condition)
        => TryCommitSemantic(ManualHandoverSemanticEventType.TransferConfirmed,
            evidence, default, 0, out rejection, out condition);

    public bool TryCommitRelease(ManualHandoverConditionSnapshot evidence,
        out ManualHandoverCommitRejection rejection,
        out ManualHandoverConditionResult condition)
        => TryCommitSemantic(ManualHandoverSemanticEventType.ReleaseConfirmed,
            evidence, default, 0, out rejection, out condition);

    public bool TryCommitCompletion(ManualHandoverConditionSnapshot evidence,
        ManualHandoverCompletionRun run, long requiredWindowMilliseconds,
        out ManualHandoverCommitRejection rejection,
        out ManualHandoverConditionResult condition)
        => TryCommitSemantic(ManualHandoverSemanticEventType.CompletionConfirmed,
            evidence, run, requiredWindowMilliseconds, out rejection, out condition);

    private bool TryCommitSemantic(ManualHandoverSemanticEventType eventType,
        ManualHandoverConditionSnapshot evidence, ManualHandoverCompletionRun run,
        long requiredWindowMilliseconds,
        out ManualHandoverCommitRejection rejection,
        out ManualHandoverConditionResult condition)
    {
        bool runnerAvailable = Runner != null && Runner.IsRunning && Object != null;
        bool hasAuthority = runnerAvailable && HasStateAuthority;
        if (!runnerAvailable)
        { condition = default; rejection = ManualHandoverCommitRejection.RunnerUnavailable; return false; }
        if (!hasAuthority)
        { condition = default; rejection = ManualHandoverCommitRejection.NoStateAuthority; return false; }
        ManualHandoverSessionNetwork sessionNetwork = ManualHandoverSessionNetwork.Instance;
        if (sessionNetwork == null || sessionNetwork.Object == null
            || sessionNetwork.Runner != Runner || !sessionNetwork.HasStateAuthority
            || !ManualHandoverSessionNetwork.TryReadLifecycle(
                out ManualHandoverSessionLifecycleSnapshot lifecycle)
            || lifecycle.State != ManualHandoverSessionLifecycleState.Active
            || !lifecycle.HasRetainedSession)
        { condition = default; rejection = ManualHandoverCommitRejection.SessionUnavailable; return false; }

        long evidenceTime = CurrentSharedTimestamp();
        long commitTime = evidenceTime > SharedTimestampValue
            ? evidenceTime : SharedTimestampValue + 1;
        SharedControlState current = ReadCurrentControl();
        if (!ManualHandoverProductionCommitContract.TryBuild(eventType, evidence,
                lifecycle.RetainedSession.Session, current,
                AreSessionParticipantsConnected(lifecycle.RetainedSession.Session),
                true, true, run, requiredWindowMilliseconds, evidenceTime, commitTime,
                out ManualHandoverCommittedSnapshot commit,
                out rejection, out condition)) return false;

        NetworkString<_128> coordination = default;
        NetworkString<_64> source = default;
        NetworkString<_128> targetSession = default;
        if (!CanonicalBottlePhotonContract.Fits(commit.CoordinationSessionId,
                ManualHandoverTransportContract.CoordinationSessionCapacity)
            || !CanonicalBottlePhotonContract.Fits(commit.TargetBottleKey.SourceId,
                CanonicalBottlePhotonContract.SourceIdCapacity)
            || !CanonicalBottlePhotonContract.Fits(commit.TargetBottleKey.SessionId,
                CanonicalBottlePhotonContract.SessionIdCapacity)
            || !coordination.Set(commit.CoordinationSessionId)
            || !source.Set(commit.TargetBottleKey.SourceId)
            || !targetSession.Set(commit.TargetBottleKey.SessionId))
        { rejection = ManualHandoverCommitRejection.NetworkEncodingFailed; return false; }

        // All payload fields are written in this authority update. SequenceValue is the last write
        // and the only publication barrier accepted by TryReadSemanticCommit on remote peers.
        TaskPhaseValue = (int)commit.ToPhase;
        OwnerTypeValue = (int)commit.NewOwnerType;
        OwnerIdValue = commit.NewOwnerId;
        SharedTimestampValue = commit.SharedTimestamp;
        SemanticEventTypeValue = (int)commit.EventType;
        SemanticFromPhaseValue = (int)commit.FromPhase;
        SemanticPreviousOwnerTypeValue = (int)commit.PreviousOwnerType;
        SemanticPreviousOwnerIdValue = commit.PreviousOwnerId;
        SemanticCoordinationSessionValue = coordination;
        SemanticTargetSourceValue = source;
        SemanticTargetSessionValue = targetSession;
        SemanticTargetObjectValue = commit.TargetBottleKey.ObjectId;
        SemanticCommitSequenceValue = commit.CommitSequence;
        SequenceValue = commit.CommitSequence;
        LogControlUpdate();
        Debug.Log("[SharedTeamState] SEMANTIC_COMMIT"
            + " sharedTimestamp=" + commit.SharedTimestamp
            + " coordinationSession=" + commit.CoordinationSessionId
            + " target=" + commit.TargetBottleKey
            + " fromPhase=" + commit.FromPhase + " toPhase=" + commit.ToPhase
            + " previousOwner=" + commit.PreviousOwnerType + ":" + commit.PreviousOwnerId
            + " newOwner=" + commit.NewOwnerType + ":" + commit.NewOwnerId
            + " event=" + commit.EventType + " commitSequence=" + commit.CommitSequence);
        return true;
    }

    private SharedControlState ReadCurrentControl() => new SharedControlState
    {
        target_id = TargetIdValue,
        owner_type = (SharedControlOwnerType)OwnerTypeValue,
        owner_id = OwnerIdValue,
        task_phase = (TaskPhase)TaskPhaseValue,
        sequence = SequenceValue,
        shared_timestamp = SharedTimestampValue
    };

    private bool AreSessionParticipantsConnected(ManualHandoverSession session)
    {
        bool giver = false;
        bool receiver = false;
        NetworkUserAvatar[] avatars = FindObjectsByType<NetworkUserAvatar>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (NetworkUserAvatar avatar in avatars)
        {
            if (avatar == null || !avatar.IsNetworkStateReady || avatar.Object == null
                || avatar.Runner != Runner) continue;
            bool playerActive = false;
            foreach (PlayerRef player in Runner.ActivePlayers)
                if (player == avatar.Object.InputAuthority || player == avatar.Object.StateAuthority)
                { playerActive = true; break; }
            if (!playerActive) continue;
            if (avatar.ParticipantId == session.RoleBinding.GiverParticipantId) giver = true;
            if (avatar.ParticipantId == session.RoleBinding.ReceiverParticipantId) receiver = true;
        }
        return giver && receiver;
    }

    private bool TrySetControl(int? targetId, SharedControlOwnerType? ownerType, int? ownerId)
    {
        if (!HasStateAuthority || Runner == null) return false;
        if (targetId.HasValue) TargetIdValue = targetId.Value;
        if (ownerType.HasValue) OwnerTypeValue = (int)ownerType.Value;
        if (ownerId.HasValue) OwnerIdValue = ownerId.Value;
        AdvanceVersion();
        LogControlUpdate();
        return true;
    }

    private void AdvanceVersion()
    {
        SequenceValue = SequenceValue == int.MaxValue ? 1 : SequenceValue + 1;
        long timestamp = CurrentSharedTimestamp();
        SharedTimestampValue = timestamp > SharedTimestampValue ? timestamp : SharedTimestampValue + 1;
    }

    private void LogControlUpdate()
    {
        if (enableEventLogs)
            Debug.Log("[SharedTeamState] CONTROL sequence=" + SequenceValue
                + " timestamp=" + SharedTimestampValue + " phase=" + TaskPhaseValue);
    }

    private long CurrentSharedTimestamp() => Runner == null ? 0L : (long)(Runner.SimulationTime * 1000.0);
#else
    private void Awake() { Instance = this; }
#endif

    private void OnDestroy() { if (Instance == this) Instance = null; }

    public static bool TryRead(out SharedControlState state)
    {
#if FUSION_WEAVER && FUSION2
        SharedTeamControlStateNetwork item = Instance;
        if (item != null && item.Object != null)
        {
            if (!CoordinationStateMachine.TryParsePhase(item.TaskPhaseValue, out TaskPhase phase))
            {
                state = default;
                return false;
            }
            state = new SharedControlState
            {
                target_id = item.TargetIdValue,
                owner_type = (SharedControlOwnerType)item.OwnerTypeValue,
                owner_id = item.OwnerIdValue,
                task_phase = phase,
                sequence = item.SequenceValue,
                shared_timestamp = item.SharedTimestampValue
            };
            if (item.SemanticCommitSequenceValue == item.SequenceValue
                && item.SequenceValue > 0
                && !TryReadSemanticCommit(out _))
            {
                state = default;
                return false;
            }
            return true;
        }
#endif
        state = default;
        return false;
    }

    /// <summary>Returns only the currently published semantic commit, after its sequence barrier.</summary>
    public static bool TryReadSemanticCommit(out ManualHandoverCommittedSnapshot commit)
    {
        commit = default;
#if FUSION_WEAVER && FUSION2
        SharedTeamControlStateNetwork item = Instance;
        if (item == null || item.Object == null || item.SemanticCommitSequenceValue <= 0
            || item.SemanticCommitSequenceValue != item.SequenceValue
            || !CoordinationStateMachine.TryParsePhase(item.SemanticFromPhaseValue,
                out TaskPhase fromPhase)
            || !CoordinationStateMachine.TryParsePhase(item.TaskPhaseValue,
                out TaskPhase toPhase)
            || item.SemanticEventTypeValue < (int)ManualHandoverSemanticEventType.TransferConfirmed
            || item.SemanticEventTypeValue > (int)ManualHandoverSemanticEventType.CompletionConfirmed)
            return false;
        string coordinationId = item.SemanticCoordinationSessionValue.ToString();
        string sourceId = item.SemanticTargetSourceValue.ToString();
        string targetSessionId = item.SemanticTargetSessionValue.ToString();
        if (string.IsNullOrWhiteSpace(coordinationId)
            || string.IsNullOrWhiteSpace(sourceId)
            || string.IsNullOrWhiteSpace(targetSessionId)) return false;
        CanonicalBottleIdentity target = new CanonicalBottleIdentity(
            sourceId, targetSessionId, item.SemanticTargetObjectValue);
        ManualHandoverControlCommitPlan plan = new ManualHandoverControlCommitPlan(
            (ManualHandoverSemanticEventType)item.SemanticEventTypeValue,
            coordinationId, target, fromPhase, toPhase,
            (SharedControlOwnerType)item.SemanticPreviousOwnerTypeValue,
            item.SemanticPreviousOwnerIdValue,
            (SharedControlOwnerType)item.OwnerTypeValue, item.OwnerIdValue);
        ManualHandoverCommittedSnapshot candidate = new ManualHandoverCommittedSnapshot(
            plan, item.SemanticCommitSequenceValue, item.SharedTimestampValue);
        if (!ManualHandoverProductionCommitContract.IsValidObservation(
                item.ReadCurrentControl(), candidate)) return false;
        commit = candidate;
        return true;
#else
        return false;
#endif
    }
}
