using System;
using UnityEngine;

#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

/// <summary>Development-only fixed semantic evidence for two-peer commit observation.</summary>
public sealed class ManualHandoverCommitRuntimeProbe : MonoBehaviour
{
    private const string EnableArgument = "-p103aCommitProbe";
    private const string RoleArgument = "-p103aCommitRole";
    private const string SessionArgument = "-p103aCommitSession";
    private static readonly CanonicalBottleIdentity Target =
        new CanonicalBottleIdentity("p103a-commit-probe", "fixed-bottle-session", 42UL);
    private string role;
    private string sessionId;
    private int stage;
    private float nextStageTime;
    private int lastSequence = -1;
    private bool joinRequested;
    private ManualHandoverCompletionRun completionRun;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
        return;
#else
        if (!Debug.isDebugBuild) return;
        string[] args = Environment.GetCommandLineArgs();
        bool enabled = false;
        string requestedRole = "observer";
        string requestedSession = "p103a-commit-runtime";
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], EnableArgument, StringComparison.OrdinalIgnoreCase))
                enabled = true;
            if (i + 1 < args.Length
                && string.Equals(args[i], RoleArgument, StringComparison.OrdinalIgnoreCase))
                requestedRole = args[i + 1];
            if (i + 1 < args.Length
                && string.Equals(args[i], SessionArgument, StringComparison.OrdinalIgnoreCase))
                requestedSession = args[i + 1];
        }
        if (!enabled) return;
        GameObject holder = new GameObject(nameof(ManualHandoverCommitRuntimeProbe));
        DontDestroyOnLoad(holder);
        var probe = holder.AddComponent<ManualHandoverCommitRuntimeProbe>();
        probe.role = requestedRole;
        probe.sessionId = requestedSession;
        Debug.Log("[P103A-COMMIT] START role=" + requestedRole + " session=" + requestedSession);
#endif
    }

#if FUSION_WEAVER && FUSION2
    private void Update()
    {
        TryStartSharedRoom();
        SharedTeamControlStateNetwork control = SharedTeamControlStateNetwork.Instance;
        ManualHandoverSessionNetwork sessionNetwork = ManualHandoverSessionNetwork.Instance;
        if (control == null || control.Object == null || control.Runner == null
            || !control.Runner.IsRunning) return;
        Observe(control);
        if (string.Equals(role, "observer", StringComparison.OrdinalIgnoreCase))
        {
            RecordObservationFrame(control);
            return;
        }
        if (!string.Equals(role, "authority", StringComparison.OrdinalIgnoreCase)
            || !control.HasStateAuthority || sessionNetwork == null
            || sessionNetwork.Object == null || !sessionNetwork.HasStateAuthority
            || Time.realtimeSinceStartup < nextStageTime) return;
        int players = 0;
        foreach (PlayerRef ignored in control.Runner.ActivePlayers) players++;
        if (players < 2) return;
        ManualHandoverSession session = CreateSession();
        if (!session.IsValid) return;

        bool accepted = false;
        string detail = "";
        switch (stage)
        {
            case 0:
                accepted = control.TrySetOwnership(SharedControlOwnerType.Robot, 10);
                detail = "set-giver-owner";
                break;
            case 1:
                accepted = control.TryRequestTaskPhaseTransition(TaskPhase.Preparing,
                    PreparatoryGuards(), out AuthoritativeTransitionRejection p1);
                detail = "preparing:" + p1.Kind + ":" + p1.FsmReason;
                break;
            case 2:
                accepted = control.TryRequestTaskPhaseTransition(TaskPhase.Ready,
                    PreparatoryGuards(), out AuthoritativeTransitionRejection p2);
                detail = "ready:" + p2.Kind + ":" + p2.FsmReason;
                break;
            case 3:
                accepted = sessionNetwork.TryInitializeCoordinatedSession(session, out detail);
                break;
            case 4:
                accepted = control.TryCommitTransfer(Evidence(TaskPhase.Ready, true, true),
                    out ManualHandoverCommitRejection transferReason,
                    out ManualHandoverConditionResult transferCondition);
                detail = "transfer:" + transferReason + ":" + transferCondition.Reason;
                break;
            case 5:
                ManualHandoverConditionSnapshot release = Evidence(TaskPhase.Transfer, false, true);
                accepted = control.TryCommitRelease(release,
                    out ManualHandoverCommitRejection releaseReason,
                    out ManualHandoverConditionResult releaseCondition);
                int afterFirst = control.SequenceValue;
                bool duplicate = control.TryCommitRelease(release,
                    out ManualHandoverCommitRejection duplicateReason, out _);
                Debug.Log("[P103A-COMMIT] DUPLICATE first=" + accepted
                    + " second=" + duplicate + " firstSequence=" + afterFirst
                    + " afterSequence=" + control.SequenceValue
                    + " secondReason=" + duplicateReason);
                detail = "release:" + releaseReason + ":" + releaseCondition.Reason;
                break;
            case 6:
                long now = (long)(control.Runner.SimulationTime * 1000.0);
                ManualHandoverConditionSnapshot completion =
                    Evidence(TaskPhase.Released, false, true);
                completionRun = ManualHandoverConditionContract.AdvanceCompletionRun(
                    completionRun, completion, now, 250);
                if (!completionRun.IsTracking || now - completionRun.StartedAtMilliseconds < 500)
                { nextStageTime = Time.realtimeSinceStartup + 0.05f; return; }
                accepted = control.TryCommitCompletion(completion, completionRun, 500,
                    out ManualHandoverCommitRejection completionReason,
                    out ManualHandoverConditionResult completionCondition);
                detail = "completion:" + completionReason + ":" + completionCondition.Reason;
                break;
            default:
                return;
        }
        Debug.Log("[P103A-COMMIT] STEP stage=" + stage + " accepted=" + accepted
            + " detail=" + detail + " phase=" + control.TaskPhaseValue
            + " owner=" + control.OwnerTypeValue + ":" + control.OwnerIdValue
            + " sequence=" + control.SequenceValue);
        if (accepted) stage++;
        nextStageTime = Time.realtimeSinceStartup + (accepted ? 0.75f : 1f);
    }

    private void TryStartSharedRoom()
    {
        if (joinRequested) return;
        PhotonFusionSharedRoomBootstrap bootstrap = FindFirstObjectByType<
            PhotonFusionSharedRoomBootstrap>(FindObjectsInactive.Exclude);
        if (bootstrap == null) return;
        joinRequested = true;
        if (bootstrap.IsRunning) return;
        PhotonSharedMRSessionSettings settings = bootstrap.defaultSessionSettings != null
            ? bootstrap.defaultSessionSettings.Clone()
            : PhotonSharedMRSessionSettings.CreateDefault();
        settings.participantId = string.Equals(role, "authority", StringComparison.OrdinalIgnoreCase)
            ? SharedMRParticipantId.User1 : SharedMRParticipantId.User2;
        settings.userName = "P103A-" + role;
        settings.roomName = sessionId;
        settings.Sanitize();
        Debug.Log("[P103A-COMMIT] JOIN_REQUEST role=" + role + " room=" + sessionId);
        _ = bootstrap.StartSharedRoom(settings);
    }

    private void Observe(SharedTeamControlStateNetwork control)
    {
        if (control.SequenceValue == lastSequence) return;
        lastSequence = control.SequenceValue;
        bool validControl = SharedTeamControlStateNetwork.TryRead(out SharedControlState state);
        bool validCommit = SharedTeamControlStateNetwork.TryReadSemanticCommit(
            out ManualHandoverCommittedSnapshot commit);
        Debug.Log("[P103A-COMMIT] OBSERVE role=" + role
            + " stateAuthority=" + control.HasStateAuthority
            + " validControl=" + validControl
            + " phase=" + (validControl ? state.task_phase.ToString() : "invalid")
            + " owner=" + (validControl ? state.owner_type + ":" + state.owner_id : "invalid")
            + " sequence=" + control.SequenceValue
            + " timestamp=" + control.SharedTimestampValue
            + " validCommit=" + validCommit
            + " event=" + (validCommit ? commit.EventType.ToString() : "none")
            + " commitSequence=" + (validCommit ? commit.CommitSequence : 0)
            + " session=" + (validCommit ? commit.CoordinationSessionId : "none")
            + " target=" + (validCommit ? commit.TargetBottleKey.ToString() : "none"));
    }

    private void RecordObservationFrame(SharedTeamControlStateNetwork control)
    {
        bool valid = SharedTeamControlStateNetwork.TryRead(out SharedControlState state);
        bool semantic = SharedTeamControlStateNetwork.TryReadSemanticCommit(
            out ManualHandoverCommittedSnapshot commit);
        bool forbidden = valid && ((state.task_phase == TaskPhase.Released
                && state.owner_type == SharedControlOwnerType.Robot && state.owner_id == 10)
            || (state.task_phase == TaskPhase.Transfer
                && state.owner_type == SharedControlOwnerType.Robot && state.owner_id == 20));
        Debug.Log("[P103A-COMMIT] FRAME valid=" + valid
            + " phase=" + (valid ? state.task_phase.ToString() : "invalid")
            + " owner=" + (valid ? state.owner_type + ":" + state.owner_id : "invalid")
            + " sequence=" + control.SequenceValue
            + " timestamp=" + control.SharedTimestampValue
            + " semantic=" + semantic
            + " event=" + (semantic ? commit.EventType.ToString() : "none")
            + " commitSequence=" + (semantic ? commit.CommitSequence : 0)
            + " forbidden=" + forbidden);
    }

    private ManualHandoverSession CreateSession()
    {
        if (!ManualHandoverRoleBinding.TryCreate(
                SharedMRParticipantId.User1, 10, SharedMRParticipantId.User2, 20,
                out ManualHandoverRoleBinding roles)
            || !ManualHandoverSession.TryCreate(sessionId, roles, Target,
                0UL, 0UL, out ManualHandoverSession session)) return default;
        return session;
    }

    private ManualHandoverConditionSnapshot Evidence(TaskPhase phase, bool giver, bool receiver)
    {
        var giverEvidence = new ManualHandoverHoldEvidence(giver
            ? ManualHandoverConditionTruth.True : ManualHandoverConditionTruth.False,
            Target, true, true);
        var receiverEvidence = new ManualHandoverHoldEvidence(receiver
            ? ManualHandoverConditionTruth.True : ManualHandoverConditionTruth.False,
            Target, true, true);
        return new ManualHandoverConditionSnapshot(phase,
            ManualHandoverSessionLifecycleState.Active, CreateSession(), sessionId,
            true, giverEvidence, receiverEvidence, true, SharedControlOwnerType.Robot,
            phase == TaskPhase.Released ? 20 : 10, ManualHandoverConditionTruth.False);
    }

    private static CoordinationInputSnapshot PreparatoryGuards() =>
        new CoordinationInputSnapshot(true, true, false, false, false,
            true, true, true);
#endif
}
