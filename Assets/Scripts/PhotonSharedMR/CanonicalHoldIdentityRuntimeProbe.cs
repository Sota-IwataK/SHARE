using System;
using RosMessageTypes.ShareSemanticInterfaces;
using UnityEngine;

#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

/// <summary>Opt-in development probe for the P1-03B-00 production read gate.</summary>
public sealed class CanonicalHoldIdentityRuntimeProbe : MonoBehaviour
{
    private static readonly CanonicalBottleIdentity Target =
        new CanonicalBottleIdentity("p103b00-source", "object-session", 42UL);
    private string role;
    private string room;
    private bool joinRequested;
    private bool submitted;
    private bool gateLogged;
    private int stage;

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
        string requestedRoom = "p103b00-runtime";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "-p103b00IdentityProbe") enabled = true;
            if (i + 1 < args.Length && args[i] == "-p103b00Role") requestedRole = args[i + 1];
            if (i + 1 < args.Length && args[i] == "-p103b00Room") requestedRoom = args[i + 1];
        }
        if (!enabled) return;
        GameObject holder = new GameObject(nameof(CanonicalHoldIdentityRuntimeProbe));
        DontDestroyOnLoad(holder);
        var probe = holder.AddComponent<CanonicalHoldIdentityRuntimeProbe>();
        probe.role = requestedRole;
        probe.room = requestedRoom;
        Debug.Log("[P103B00] START role=" + requestedRole + " room=" + requestedRoom);
#endif
    }

#if FUSION_WEAVER && FUSION2
    private void Update()
    {
        TryJoin();
        SharedPairSemanticStateNetwork pairNetwork = SharedPairSemanticStateNetwork.Instance;
        SharedTeamControlStateNetwork control = SharedTeamControlStateNetwork.Instance;
        ManualHandoverSessionNetwork sessionNetwork = ManualHandoverSessionNetwork.Instance;
        if (pairNetwork == null || pairNetwork.Object == null || pairNetwork.Runner == null
            || !pairNetwork.Runner.IsRunning || control == null || sessionNetwork == null
            || NetworkUserAvatar.Local == null) return;
        int players = 0;
        foreach (PlayerRef ignored in pairNetwork.Runner.ActivePlayers) players++;
        if (players < 2) return;

        if (!submitted) SubmitLocalPair(NetworkUserAvatar.Local.ParticipantId);
        if (role == "authority" && control.HasStateAuthority
            && sessionNetwork.HasStateAuthority)
            AdvanceAuthority(control, sessionNetwork);
        CheckGate();
    }

    private void TryJoin()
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
        settings.participantId = role == "authority"
            ? SharedMRParticipantId.User1 : SharedMRParticipantId.User2;
        settings.userName = "P103B00-" + role;
        settings.roomName = room;
        settings.Sanitize();
        Debug.Log("[P103B00] JOIN_REQUEST role=" + role + " room=" + room);
        _ = bootstrap.StartSharedRoom(settings);
    }

    private void SubmitLocalPair(SharedMRParticipantId participant)
    {
        if (participant != SharedMRParticipantId.User1
            && participant != SharedMRParticipantId.User2) return;
        LocalHoldStateIngress ingress = FindFirstObjectByType<LocalHoldStateIngress>(
            FindObjectsInactive.Exclude);
        if (ingress == null) return;
        bool holds = participant == SharedMRParticipantId.User2;
        var message = new LocalHoldStateMsg
        {
            participant_id = participant.ToString(),
            session_id = "p103b00-writer-" + participant,
            sequence = 1UL,
            valid = true,
            holds_object = holds,
            held_object_valid = holds,
            held_object_id = holds ? 42L : 0L,
            canonical_held_valid = true,
            canonical_held_source_id = Target.SourceId,
            canonical_held_session_id = Target.SessionId,
            canonical_held_object_id = Target.ObjectId
        };
        if (!LocalHoldRosMapper.TryMap(message, out LocalHoldRosSnapshot mapped)) return;
        submitted = ingress.Submit(mapped.semantic);
        Debug.Log("[P103B00] SUBMIT role=" + role + " accepted=" + submitted
            + " holds=" + holds + " key=" + mapped.semantic.canonical_held_key
            + " writer=" + mapped.semantic.session_id
            + " sequence=" + mapped.semantic.sequence);
    }

    private void AdvanceAuthority(SharedTeamControlStateNetwork control,
        ManualHandoverSessionNetwork sessionNetwork)
    {
        bool accepted = false;
        string reason = string.Empty;
        switch (stage)
        {
            case 0:
                accepted = control.TrySetOwnership(SharedControlOwnerType.Robot, 10);
                reason = "giver-owner";
                break;
            case 1:
                if (!ManualHandoverRoleBinding.TryCreate(
                        SharedMRParticipantId.User1, 10,
                        SharedMRParticipantId.User2, 20,
                        out ManualHandoverRoleBinding roles)
                    || !ManualHandoverSession.TryCreate(room, roles, Target,
                        0UL, 0UL, out ManualHandoverSession session)) return;
                accepted = sessionNetwork.TryInitializeCoordinatedSession(session, out reason);
                break;
            case 2:
                accepted = control.TrySetOwnership(SharedControlOwnerType.Robot, 20);
                reason = "receiver-owner";
                break;
            default:
                return;
        }
        Debug.Log("[P103B00] SETUP stage=" + stage + " accepted=" + accepted
            + " reason=" + reason);
        if (accepted) stage++;
    }

    private void CheckGate()
    {
        if (gateLogged || !SharedTeamState.TryReadPair(SharedMRParticipantId.User1,
                out PairSemanticState giver)
            || !SharedTeamState.TryReadPair(SharedMRParticipantId.User2,
                out PairSemanticState receiver)
            || !SharedTeamState.TryReadControl(out SharedControlState control)
            || !ManualHandoverSessionNetwork.TryReadLifecycle(
                out ManualHandoverSessionLifecycleSnapshot lifecycle)
            || !ManualHandoverSessionNetwork.TryReadFailureState(
                out ManualHandoverFailureState failure, out string failureSession)) return;
        if (lifecycle.State != ManualHandoverSessionLifecycleState.Active
            || !lifecycle.HasRetainedSession
            || lifecycle.RetainedSession.Session.TargetBottleKey != Target
            || failureSession != room || failure != ManualHandoverFailureState.Clear
            || control.owner_type != SharedControlOwnerType.Robot || control.owner_id != 20
            || !giver.valid || giver.stale || giver.holds_object
            || !receiver.valid || receiver.stale || !receiver.holds_object
            || !giver.canonical_held_key.HasValue || giver.canonical_held_key.Value != Target
            || !receiver.canonical_held_key.HasValue || receiver.canonical_held_key.Value != Target
            || giver.source_sequence != 1UL || receiver.source_sequence != 1UL) return;
        gateLogged = true;
        Debug.Log("[P103B00] GATE PASS role=" + role + " target=" + Target
            + " giver=" + giver.holds_object + "/" + giver.canonical_held_key
            + "/" + giver.session_id + "/" + giver.source_sequence
            + " receiver=" + receiver.holds_object + "/" + receiver.canonical_held_key
            + "/" + receiver.session_id + "/" + receiver.source_sequence
            + " owner=" + control.owner_type + ":" + control.owner_id
            + " failure=" + failure + " coordination=" + failureSession);
    }
#endif
}
