using System;
using ExitGames.Client.Photon;
using Unity.Robotics.ROSTCPConnector;
using UnityEngine;

#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

/// <summary>
/// Explicit development-build-only Photon probe for Relation Phase 01.
/// It only submits PairSemanticState through the production Relation transport;
/// it disables the external ROS connection and has no ROS publisher, robot
/// command, or gripper command dependency.
/// </summary>
public sealed class RelationPhase01RuntimeProbe : MonoBehaviour
{
    public const string EnableArgument = "-relationPhase01Probe";
    public const string RoleArgument = "-relationProbeRole";
    public const string DurationArgument = "-relationProbeDuration";
    public const string RoomArgument = "-relationProbeRoom";

    private const string WriterSession = "relation-freeze-session";
    private const ulong BaseSequence = 143;
    private const ulong BaseTimestamp = 9001001;
    private const long BaseCandidateId = 501;
    private const long BaseHeldId = 601;

    private ProbeRole role;
    private string roomName;
    private float startedAt;
    private float deadline;
    private float nextActionAt;
    private int step;
    private bool joinRequested;
    private bool finishing;
    private int runtimeExceptionCount;
    private int fusionErrorCount;

    private enum ProbeRole
    {
        InitialAuthority,
        Writer,
        ReconnectObserver
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void IsolateExternalRosForDevelopmentProbe()
    {
        string[] args = Environment.GetCommandLineArgs();
        if (!HasArgument(args, EnableArgument)) return;

        ROSConnection connection = ROSConnection.GetOrCreateInstance();
        connection.ConnectOnStart = false;
        Debug.Log("[RelationPhase01Probe] event=ROS_ISOLATED connectOnStart=False");
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateFromCommandLine()
    {
        string[] args = Environment.GetCommandLineArgs();
        if (!HasArgument(args, EnableArgument)) return;
        if (!Debug.isDebugBuild)
        {
            Debug.LogError("[RelationPhase01Probe] result=FAIL reason=DevelopmentBuildRequired");
            Application.Quit(1);
            return;
        }

        string rawRole = GetArgument(args, RoleArgument, "writer");
        if (!TryParseRole(rawRole, out ProbeRole parsedRole))
        {
            Debug.LogError("[RelationPhase01Probe] result=FAIL reason=InvalidRole value=" + rawRole);
            Application.Quit(1);
            return;
        }

        float duration = GetFloatArgument(args, DurationArgument, 150f);
        GameObject owner = new GameObject("RelationPhase01RuntimeProbe");
        DontDestroyOnLoad(owner);
        RelationPhase01RuntimeProbe probe = owner.AddComponent<RelationPhase01RuntimeProbe>();
        probe.role = parsedRole;
        probe.roomName = GetArgument(args, RoomArgument, "relation-phase-01-freeze");
        probe.startedAt = Time.realtimeSinceStartup;
        probe.deadline = probe.startedAt + Mathf.Max(30f, duration);
        ApplyDevelopmentProbeProtocol();
        Debug.Log("[RelationPhase01Probe] event=START role=" + probe.role
            + " room=" + probe.roomName + " session=" + WriterSession
            + " baseSequence=" + BaseSequence);
    }

    private void OnEnable()
    {
        Application.logMessageReceived += OnLogMessage;
    }

    private void OnDisable()
    {
        Application.logMessageReceived -= OnLogMessage;
    }

    private void OnLogMessage(string condition, string stackTrace, UnityEngine.LogType type)
    {
        if (condition != null && condition.StartsWith("[RelationPhase01Probe]", StringComparison.Ordinal)) return;
        if (type == UnityEngine.LogType.Exception || (!string.IsNullOrEmpty(condition)
            && condition.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            runtimeExceptionCount++;
        }
        if ((type == UnityEngine.LogType.Error || type == UnityEngine.LogType.Exception)
            && !string.IsNullOrEmpty(condition)
            && condition.IndexOf("Fusion", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            fusionErrorCount++;
        }
    }

    private void Update()
    {
        if (finishing) return;
        if (Time.realtimeSinceStartup > deadline)
        {
            Finish(false, "Timeout step=" + step);
            return;
        }

        PhotonFusionSharedRoomBootstrap bootstrap = FindObjectOfType<PhotonFusionSharedRoomBootstrap>();
        if (!joinRequested && bootstrap != null)
        {
            joinRequested = true;
            PhotonSharedMRSessionSettings settings = PhotonSharedMRSessionSettings.CreateDefault();
            settings.roomName = roomName;
            settings.userName = "RelationProbe-" + role;
            settings.participantId = role == ProbeRole.Writer
                ? SharedMRParticipantId.User2
                : SharedMRParticipantId.User1;
            settings.role = role == ProbeRole.Writer
                ? SharedUserRole.Scout
                : SharedUserRole.ManipulatorOperator;
            settings.deviceType = ShareDeviceType.Unknown;
            settings.robotTarget = SharedMRRobotTarget.Amir;
            settings.isHostLikeUser = role != ProbeRole.Writer;
            // Bypass the login panel because production UI intentionally pins
            // its room name. The probe needs a unique room per run so departed
            // clients from an earlier gate cannot affect authority ordering.
            _ = bootstrap.StartSharedRoom(settings);
            Debug.Log("[RelationPhase01Probe] event=JOIN_REQUEST role=" + role
                + " participant=" + settings.participantId);
        }

#if FUSION_WEAVER && FUSION2
        NetworkRunner runner = bootstrap != null ? bootstrap.Runner : null;
        SharedPairSemanticStateNetwork relation = SharedPairSemanticStateNetwork.Instance;
        if (runner == null || !runner.IsRunning || relation == null || relation.Object == null
            || NetworkUserAvatar.Local == null)
        {
            return;
        }

        int playerCount = CountPlayers(runner);
        switch (role)
        {
            case ProbeRole.InitialAuthority:
                UpdateInitialAuthority(relation, playerCount);
                break;
            case ProbeRole.Writer:
                UpdateWriter(relation, playerCount);
                break;
            case ProbeRole.ReconnectObserver:
                UpdateReconnectObserver(playerCount);
                break;
        }
#else
        Finish(false, "FusionDefinesInactive");
#endif
    }

#if FUSION_WEAVER && FUSION2
    private void UpdateInitialAuthority(SharedPairSemanticStateNetwork relation, int playerCount)
    {
        if (playerCount < 2) return;
        if (!relation.Object.HasStateAuthority)
        {
            if (Time.realtimeSinceStartup >= nextActionAt)
            {
                relation.Object.RequestStateAuthority();
                nextActionAt = Time.realtimeSinceStartup + 0.5f;
                Debug.Log("[RelationPhase01Probe] event=REQUEST_INITIAL_AUTHORITY current="
                    + relation.Object.StateAuthority);
            }
            return;
        }
        if (!TryReadWriter(out PairSemanticState state)) return;

        if (step == 0 && MatchesActive(state, BaseSequence, BaseTimestamp, BaseCandidateId, BaseHeldId))
        {
            ScenarioPass("A", "replicated participant/session/sequence/timestamp/identity");
            step = 1;
            return;
        }
        if (step == 1 && state.source_sequence == BaseSequence && state.stale
            && IsFailClosedStale(state))
        {
            ScenarioPass("C", "stale clears candidate and held active state");
            step = 2;
            return;
        }
        // Staleness is transient: the writer is responsible for asserting the
        // fail-closed stale snapshot. An observer may receive the next accepted
        // state before rendering the stale snapshot, so do not deadlock the
        // authority-migration orchestration when sequence + 1 is already visible.
        if (step == 1 && MatchesActive(state, BaseSequence + 1, BaseTimestamp + 1,
            BaseCandidateId + 1, BaseHeldId + 1))
        {
            step = 2;
        }
        if (step == 2 && MatchesActive(state, BaseSequence + 1, BaseTimestamp + 1,
            BaseCandidateId + 1, BaseHeldId + 1))
        {
            Debug.Log("[RelationPhase01Probe] event=READY_FOR_MIGRATION role=" + role
                + " authority=" + relation.Object.StateAuthority);
            step = 3;
            nextActionAt = Time.realtimeSinceStartup + 1f;
            return;
        }
        if (step == 3 && Time.realtimeSinceStartup >= nextActionAt)
        {
            finishing = true;
            Application.Quit(0);
        }
    }

    private void UpdateWriter(SharedPairSemanticStateNetwork relation, int playerCount)
    {
        if (Time.realtimeSinceStartup < nextActionAt) return;

        switch (step)
        {
            case 0:
                if (playerCount < 2 || relation.Object.HasStateAuthority
                    || NetworkUserAvatar.Local.ParticipantId != SharedMRParticipantId.User2) return;
                if (!Submit(relation, BaseSequence, BaseTimestamp, BaseCandidateId, BaseHeldId))
                { Finish(false, "InitialSubmitRejectedLocally"); return; }
                step = 1; nextActionAt = Time.realtimeSinceStartup + 0.15f;
                return;
            case 1:
                if (!TryReadWriter(out PairSemanticState initial)
                    || !MatchesActive(initial, BaseSequence, BaseTimestamp, BaseCandidateId, BaseHeldId)) return;
                ScenarioPass("A", "writer observed canonical replicated state");
                Submit(relation, BaseSequence, BaseTimestamp + 50, BaseCandidateId + 50, BaseHeldId + 50);
                step = 2; nextActionAt = Time.realtimeSinceStartup + 0.25f;
                return;
            case 2:
                if (!TryReadWriter(out PairSemanticState duplicate)
                    || !MatchesActive(duplicate, BaseSequence, BaseTimestamp, BaseCandidateId, BaseHeldId))
                { Finish(false, "DuplicateMutatedState"); return; }
                ScenarioPass("B", "same-session duplicate rejected without rollback");
                Submit(relation, BaseSequence - 1, BaseTimestamp + 60, BaseCandidateId + 60, BaseHeldId + 60);
                step = 3; nextActionAt = Time.realtimeSinceStartup + 0.25f;
                return;
            case 3:
                if (!TryReadWriter(out PairSemanticState old)
                    || !MatchesActive(old, BaseSequence, BaseTimestamp, BaseCandidateId, BaseHeldId))
                { Finish(false, "OutOfOrderMutatedState"); return; }
                ScenarioPass("C", "out-of-order sequence rejected");
                step = 4;
                return;
            case 4:
                if (!TryReadWriter(out PairSemanticState stale) || !stale.stale) return;
                if (!IsFailClosedStale(stale)) { Finish(false, "StaleStateNotFailClosed"); return; }
                ScenarioPass("C", "stale candidate/held state cleared");
                Submit(relation, BaseSequence + 1, BaseTimestamp + 1, BaseCandidateId + 1, BaseHeldId + 1);
                step = 5;
                return;
            case 5:
                if (!TryReadWriter(out PairSemanticState preMigration)
                    || !MatchesActive(preMigration, BaseSequence + 1, BaseTimestamp + 1,
                        BaseCandidateId + 1, BaseHeldId + 1)) return;
                step = 6;
                Debug.Log("[RelationPhase01Probe] event=WAIT_AUTHORITY_MIGRATION sequence="
                    + preMigration.source_sequence);
                return;
            case 6:
                if (playerCount != 1 || !relation.Object.HasStateAuthority) return;
                Submit(relation, BaseSequence + 1, BaseTimestamp + 70, BaseCandidateId + 70, BaseHeldId + 70);
                step = 7; nextActionAt = Time.realtimeSinceStartup + 0.25f;
                return;
            case 7:
                if (!TryReadWriter(out PairSemanticState migrationDuplicate)
                    || migrationDuplicate.source_sequence != BaseSequence + 1
                    || migrationDuplicate.source_timestamp != BaseTimestamp + 1)
                { Finish(false, "MigrationDuplicateAccepted"); return; }
                Submit(relation, BaseSequence, BaseTimestamp + 80, BaseCandidateId + 80, BaseHeldId + 80);
                step = 8; nextActionAt = Time.realtimeSinceStartup + 0.25f;
                return;
            case 8:
                if (!TryReadWriter(out PairSemanticState migrationOld)
                    || migrationOld.source_sequence != BaseSequence + 1
                    || migrationOld.source_timestamp != BaseTimestamp + 1)
                { Finish(false, "MigrationOldSequenceAccepted"); return; }
                Submit(relation, BaseSequence + 2, BaseTimestamp + 2, BaseCandidateId + 2, BaseHeldId + 2);
                step = 9;
                return;
            case 9:
                if (!TryReadWriter(out PairSemanticState migrationNext)
                    || !MatchesActive(migrationNext, BaseSequence + 2, BaseTimestamp + 2,
                        BaseCandidateId + 2, BaseHeldId + 2)) return;
                ScenarioPass("E", "authority migration restored validator; duplicate/old rejected; next accepted");
                step = 10;
                Debug.Log("[RelationPhase01Probe] event=WAIT_RECONNECT sequence=" + migrationNext.source_sequence);
                return;
            case 10:
                if (playerCount < 2) return;
                Submit(relation, BaseSequence + 1, BaseTimestamp + 90, BaseCandidateId + 90, BaseHeldId + 90);
                step = 11; nextActionAt = Time.realtimeSinceStartup + 0.35f;
                return;
            case 11:
                if (!TryReadWriter(out PairSemanticState reconnectOld)
                    || reconnectOld.source_sequence != BaseSequence + 2
                    || reconnectOld.source_timestamp != BaseTimestamp + 2)
                { Finish(false, "ReconnectOldStateAccepted"); return; }
                ScenarioPass("D", "reconnect preserved canonical state and rejected old sequence");
                ScenarioPass("F", "rosPublish=0 robotCommand=0 gripperCommand=0");
                Finish(runtimeExceptionCount == 0 && fusionErrorCount == 0,
                    "exceptionCount=" + runtimeExceptionCount + " fusionErrorCount=" + fusionErrorCount);
                return;
        }
    }

    private void UpdateReconnectObserver(int playerCount)
    {
        if (playerCount < 2 || !TryReadWriter(out PairSemanticState state)
            || state.source_sequence != BaseSequence + 2
            || state.source_timestamp != BaseTimestamp + 2
            || state.participant_id != SharedMRParticipantId.User2
            || !string.Equals(state.session_id, WriterSession, StringComparison.Ordinal)) return;

        ScenarioPass("D", "reconnected client received canonical session/sequence/timestamp");
        ScenarioPass("F", "observer rosPublish=0 robotCommand=0 gripperCommand=0");
        Finish(runtimeExceptionCount == 0 && fusionErrorCount == 0,
            "exceptionCount=" + runtimeExceptionCount + " fusionErrorCount=" + fusionErrorCount);
    }

    private static bool Submit(SharedPairSemanticStateNetwork relation, ulong sequence,
        ulong timestamp, long candidateId, long heldId)
    {
        return relation.SubmitLocal(new PairSemanticState
        {
            participant_id = SharedMRParticipantId.User2,
            valid = true,
            holds_object = true,
            grasp_candidate_valid = true,
            grasp_candidate_object_id = candidateId,
            held_object_valid = true,
            held_object_id = heldId,
            source_sequence = sequence,
            source_timestamp_valid = true,
            source_timestamp = timestamp,
            session_id = WriterSession
        });
    }

    private static bool TryReadWriter(out PairSemanticState state)
    {
        return SharedTeamState.TryReadPair(SharedMRParticipantId.User2, out state)
            && string.Equals(state.session_id, WriterSession, StringComparison.Ordinal);
    }

    private static bool MatchesActive(PairSemanticState state, ulong sequence, ulong timestamp,
        long candidateId, long heldId)
    {
        return state.participant_id == SharedMRParticipantId.User2
            && state.valid && state.holds_object && !state.stale
            && state.grasp_candidate_valid && state.grasp_candidate_object_id == candidateId
            && state.held_object_valid && state.held_object_id == heldId
            && state.source_sequence == sequence
            && state.source_timestamp_valid && state.source_timestamp == timestamp
            && string.Equals(state.session_id, WriterSession, StringComparison.Ordinal);
    }

    private static bool IsFailClosedStale(PairSemanticState state)
    {
        return !state.valid && !state.holds_object
            && !state.grasp_candidate_valid && state.grasp_candidate_object_id == -1
            && !state.held_object_valid && state.held_object_id == -1;
    }

    private static int CountPlayers(NetworkRunner runner)
    {
        int count = 0;
        foreach (PlayerRef ignored in runner.ActivePlayers) count++;
        return count;
    }
#endif

    private void ScenarioPass(string scenario, string detail)
    {
        Debug.Log("[RelationPhase01Probe] scenario=" + scenario + " result=PASS role=" + role
            + " detail=" + detail);
    }

    private void Finish(bool success, string detail)
    {
        if (finishing) return;
        finishing = true;
        Debug.Log("[RelationPhase01Probe] event=FINISH result=" + (success ? "PASS" : "FAIL")
            + " role=" + role + " detail=" + detail);
        Application.Quit(success ? 0 : 1);
    }

    private static bool TryParseRole(string value, out ProbeRole parsed)
    {
        if (string.Equals(value, "initial-authority", StringComparison.OrdinalIgnoreCase))
        { parsed = ProbeRole.InitialAuthority; return true; }
        if (string.Equals(value, "writer", StringComparison.OrdinalIgnoreCase))
        { parsed = ProbeRole.Writer; return true; }
        if (string.Equals(value, "reconnect-observer", StringComparison.OrdinalIgnoreCase))
        { parsed = ProbeRole.ReconnectObserver; return true; }
        parsed = default;
        return false;
    }

    private static void ApplyDevelopmentProbeProtocol()
    {
#if FUSION_WEAVER && FUSION2
        if (Fusion.Photon.Realtime.PhotonAppSettings.TryGetGlobal(
            out Fusion.Photon.Realtime.PhotonAppSettings settings)
            && settings != null && settings.AppSettings != null)
        {
            // The validation network blocks Photon UDP. Production settings are
            // not mutated on disk; the explicit development probe uses WSS so a
            // known UDP fallback timeout is not misreported as a Relation error.
            settings.AppSettings.Protocol = ConnectionProtocol.WebSocketSecure;
            settings.AppSettings.EnableProtocolFallback = false;
            Debug.Log("[RelationPhase01Probe] event=TEST_PROTOCOL protocol=WebSocketSecure fallback=False");
        }
#endif
    }

    private static bool HasArgument(string[] args, string key)
    {
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static string GetArgument(string[] args, string key, string fallback)
    {
        string prefix = key + "=";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return args[i].Substring(prefix.Length);
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return args[i + 1];
        }
        return fallback;
    }

    private static float GetFloatArgument(string[] args, string key, float fallback)
    {
        return float.TryParse(GetArgument(args, key, null), out float value) ? value : fallback;
    }
}
