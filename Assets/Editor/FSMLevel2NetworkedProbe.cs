#if UNITY_EDITOR && FUSION_WEAVER && FUSION2
using System;
using System.IO;
using Fusion;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Editor-only validation probe for the real Shared Team scene NetworkObject.</summary>
[InitializeOnLoad]
public static class FSMLevel2NetworkedProbe
{
    private const string Prefix = "FSMLevel2NetworkedProbe.";
    private const string ActiveKey = Prefix + "Active";
    private const string StartedKey = Prefix + "Started";
    private const string RanKey = Prefix + "Ran";
    private const string StartTimeKey = Prefix + "StartTime";
    private const string RoomKey = Prefix + "Room";
    private const string StartErrorKey = Prefix + "StartError";
    private const string ConfirmAfterKey = Prefix + "ConfirmAfter";
    private const string ConfirmPhaseKey = Prefix + "ConfirmPhase";
    private const string ConfirmSequenceKey = Prefix + "ConfirmSequence";
    private const string ConfirmTimestampKey = Prefix + "ConfirmTimestamp";
    private const string ScenePath = "Assets/Scenes/main.unity";
    private const double TimeoutSeconds = 120.0;
    private static bool attached;
    private static int failedCount;

    [Serializable]
    private sealed class Observation
    {
        public string test_id;
        public string utc_timestamp;
        public string room;
        public string object_id;
        public string local_player;
        public string state_authority;
        public bool has_state_authority;
        public string request;
        public string input_snapshot;
        public int pre_task_phase_value;
        public int pre_sequence;
        public long pre_timestamp;
        public long simulation_ms_before;
        public bool accepted;
        public string rejection_kind;
        public string fsm_reason;
        public int post_task_phase_value;
        public int post_sequence;
        public long post_timestamp;
        public long simulation_ms_after;
        public string expected;
        public string actual;
        public bool pass;
        public string error;
    }

    static FSMLevel2NetworkedProbe()
    {
        if (SessionState.GetBool(ActiveKey, false)) Attach();
    }

    public static void Run()
    {
        string path = RawPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        if (File.Exists(path)) throw new InvalidOperationException("Evidence file already exists: " + path);
        SessionState.SetBool(ActiveKey, true);
        SessionState.SetBool(StartedKey, false);
        SessionState.SetBool(RanKey, false);
        SessionState.SetFloat(StartTimeKey, (float)EditorApplication.timeSinceStartup);
        SessionState.SetString(RoomKey, "P1L2-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
        SessionState.SetString(StartErrorKey, "");
        SessionState.SetFloat(ConfirmAfterKey, 0f);
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Attach();
        Debug.Log("[FSM-L2] START room=" + SessionState.GetString(RoomKey, "") + " evidence=" + path);
        EditorApplication.EnterPlaymode();
    }

    private static void Attach()
    {
        if (attached) return;
        EditorApplication.update += Tick;
        attached = true;
    }

    private static void Tick()
    {
        if (!SessionState.GetBool(ActiveKey, false)) return;
        double elapsed = EditorApplication.timeSinceStartup - SessionState.GetFloat(StartTimeKey, 0f);
        if (elapsed > TimeoutSeconds) { Finish("timeout", 3); return; }
        if (!EditorApplication.isPlaying) return;

        PhotonFusionSharedRoomBootstrap bootstrap = UnityEngine.Object.FindFirstObjectByType<PhotonFusionSharedRoomBootstrap>();
        if (bootstrap == null) return;
        string startError = SessionState.GetString(StartErrorKey, "");
        if (!string.IsNullOrEmpty(startError)) { Finish("start_failed " + startError, 3); return; }
        if (!SessionState.GetBool(StartedKey, false))
        {
            SessionState.SetBool(StartedKey, true);
            if (Mode() == "single")
            {
                Debug.Log("[FSM-L2] SINGLE_START room=" + SessionState.GetString(RoomKey, ""));
                StartSingle(bootstrap);
            }
            else
            {
                PhotonSharedMRSessionSettings settings =
                    PhotonSharedMRSessionSettings.CreatePcObserverDefaults(ShareDeviceType.PCEditor);
                settings.roomName = SessionState.GetString(RoomKey, "P1L2-Unavailable");
                Debug.Log("[FSM-L2] JOIN_REQUEST room=" + settings.roomName);
                _ = bootstrap.StartSharedRoom(settings);
            }
            return;
        }

        if (Mode() != "single"
            && (bootstrap.LastJoinStatus == "Failed" || bootstrap.LastJoinStatus == "Exception"))
        {
            Finish("join_failed " + bootstrap.LastError, 3);
            return;
        }

        NetworkRunner runner = bootstrap.Runner;
        if (runner == null || !runner.IsRunning)
            return;
        SharedTeamControlStateNetwork control = SharedTeamControlStateNetwork.Instance;
        if (control == null || control.Object == null || !control.Object.Id.IsValid) return;
        if (control.Runner != runner) { Finish("control_runner_mismatch", 3); return; }
        if (!control.HasStateAuthority) { Finish("local_is_not_state_authority", 3); return; }
        if (SessionState.GetBool(RanKey, false))
        {
            ConfirmPersistentState(control, runner);
            return;
        }
        SessionState.SetBool(RanKey, true);

        try
        {
            CoordinationInputSnapshot valid = Inputs(true);
            RunCase("FT-B04", control, runner, (TaskPhase)99, valid,
                false, AuthoritativeTransitionRejectionKind.InvalidRequestedPhase,
                CoordinationTransitionRejectionReason.InvalidRequestedPhase, (int)TaskPhase.Independent,
                "invalid requested enum; no Networked mutation");
            RunCase("FT-B05", control, runner, TaskPhase.Transfer, valid,
                false, AuthoritativeTransitionRejectionKind.FsmRejected,
                CoordinationTransitionRejectionReason.IllegalTransition, (int)TaskPhase.Independent,
                "illegal edge; no Networked mutation");
            RunCase("FT-B07", control, runner, TaskPhase.Transfer, valid,
                false, AuthoritativeTransitionRejectionKind.FsmRejected,
                CoordinationTransitionRejectionReason.IllegalTransition, (int)TaskPhase.Independent,
                "illegal edge; no Networked mutation");
            RunCase("L2-N03", control, runner, TaskPhase.Preparing, Inputs(false),
                false, AuthoritativeTransitionRejectionKind.FsmRejected,
                CoordinationTransitionRejectionReason.InputStale, (int)TaskPhase.Independent,
                "stale input; no Networked mutation");
            RunCase("FT-B06", control, runner, TaskPhase.Preparing, valid,
                true, AuthoritativeTransitionRejectionKind.None,
                CoordinationTransitionRejectionReason.None, (int)TaskPhase.Preparing,
                "accepted; phase update, sequence increment, timestamp advances by implementation rule");
            SessionState.SetFloat(ConfirmAfterKey, (float)(runner.SimulationTime + 0.25));
            SessionState.SetInt(ConfirmPhaseKey, control.TaskPhaseValue);
            SessionState.SetInt(ConfirmSequenceKey, control.SequenceValue);
            SessionState.SetString(ConfirmTimestampKey, control.SharedTimestampValue.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError("[FSM-L2] EXCEPTION " + ex);
            Finish("exception " + ex.GetType().Name + ": " + ex.Message, 3);
        }
    }

    private static CoordinationInputSnapshot Inputs(bool fresh)
    {
        return new CoordinationInputSnapshot(true, true, true, true, true, true, fresh, true);
    }

    private static void ConfirmPersistentState(SharedTeamControlStateNetwork control, NetworkRunner runner)
    {
        if (runner.SimulationTime < SessionState.GetFloat(ConfirmAfterKey, float.MaxValue)) return;
        int expectedPhase = SessionState.GetInt(ConfirmPhaseKey, -1);
        int expectedSequence = SessionState.GetInt(ConfirmSequenceKey, -1);
        long expectedTimestamp = long.Parse(SessionState.GetString(ConfirmTimestampKey, "-1"));
        bool pass = expectedPhase == (int)TaskPhase.Preparing
            && control.TaskPhaseValue == expectedPhase
            && control.SequenceValue == expectedSequence
            && control.SharedTimestampValue == expectedTimestamp;
        if (!pass) failedCount++;
        string json = "{\"utc_timestamp\":\"" + DateTime.UtcNow.ToString("o")
            + "\",\"test_id\":\"FT-B06\",\"observation_kind\":\"post_tick_confirm\""
            + ",\"simulation_ms\":" + (long)(runner.SimulationTime * 1000.0)
            + ",\"task_phase_value\":" + control.TaskPhaseValue
            + ",\"sequence\":" + control.SequenceValue
            + ",\"timestamp\":" + control.SharedTimestampValue
            + ",\"expected_phase\":" + expectedPhase
            + ",\"expected_sequence\":" + expectedSequence
            + ",\"expected_timestamp\":" + expectedTimestamp
            + ",\"pass\":" + pass.ToString().ToLowerInvariant() + "}";
        File.WriteAllText(ConfirmPath(), json + Environment.NewLine);
        Debug.Log("[FSM-L2] CONFIRM " + json);
        Finish("completed_with_post_tick_confirm", failedCount == 0 ? 0 : 2);
    }

    private static async void StartSingle(PhotonFusionSharedRoomBootstrap bootstrap)
    {
        try
        {
            NetworkRunner runner = bootstrap.GetComponent<NetworkRunner>();
            if (runner == null) runner = bootstrap.gameObject.AddComponent<NetworkRunner>();
            runner.ProvideInput = false;
            INetworkSceneManager sceneManager = runner.GetComponent<INetworkSceneManager>();
            if (sceneManager == null) sceneManager = runner.gameObject.AddComponent<NetworkSceneManagerDefault>();
            INetworkObjectProvider objectProvider = runner.GetComponent<INetworkObjectProvider>();
            if (objectProvider == null) objectProvider = runner.gameObject.AddComponent<NetworkObjectProviderDefault>();
            NetworkSceneInfo sceneInfo = new NetworkSceneInfo();
            Scene scene = SceneManager.GetActiveScene();
            if (scene.buildIndex < 0) throw new InvalidOperationException("Main scene has no build index");
            sceneInfo.AddSceneRef(SceneRef.FromIndex(scene.buildIndex), LoadSceneMode.Additive);
            StartGameResult result = await runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Single,
                SessionName = SessionState.GetString(RoomKey, "P1L2-Single"),
                Scene = sceneInfo,
                SceneManager = sceneManager,
                ObjectProvider = objectProvider
            });
            if (!result.Ok)
                SessionState.SetString(StartErrorKey,
                    "reason=" + result.ShutdownReason + " message=" + result.ErrorMessage);
            else
                Debug.Log("[FSM-L2] SINGLE_STARTED gameMode=" + runner.GameMode
                    + " localPlayer=" + runner.LocalPlayer);
        }
        catch (Exception ex)
        {
            SessionState.SetString(StartErrorKey, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void RunCase(string id, SharedTeamControlStateNetwork control, NetworkRunner runner,
        TaskPhase requested, CoordinationInputSnapshot inputs, bool expectedAccepted,
        AuthoritativeTransitionRejectionKind expectedKind,
        CoordinationTransitionRejectionReason expectedReason, int expectedPhase, string expectedDescription)
    {
        Observation item = new Observation();
        item.test_id = id;
        item.utc_timestamp = DateTime.UtcNow.ToString("o");
        item.room = SessionState.GetString(RoomKey, "");
        item.object_id = control.Object.Id.ToString();
        item.local_player = runner.LocalPlayer.ToString();
        item.state_authority = control.Object.StateAuthority.ToString();
        item.has_state_authority = control.HasStateAuthority;
        item.request = requested.ToString();
        item.input_snapshot = inputs.InputsFresh ? "all_true" : "InputsFresh=false; other fields=true";
        item.pre_task_phase_value = control.TaskPhaseValue;
        item.pre_sequence = control.SequenceValue;
        item.pre_timestamp = control.SharedTimestampValue;
        item.simulation_ms_before = (long)(runner.SimulationTime * 1000.0);
        item.expected = expectedDescription + "; Kind=" + expectedKind + "; FsmReason=" + expectedReason;
        try
        {
            item.accepted = control.TryRequestTaskPhaseTransition(requested, inputs,
                out AuthoritativeTransitionRejection rejection);
            item.rejection_kind = rejection.Kind.ToString();
            item.fsm_reason = rejection.FsmReason.ToString();
            item.post_task_phase_value = control.TaskPhaseValue;
            item.post_sequence = control.SequenceValue;
            item.post_timestamp = control.SharedTimestampValue;
            item.simulation_ms_after = (long)(runner.SimulationTime * 1000.0);
            bool versionValid = expectedAccepted
                ? item.post_sequence == (item.pre_sequence == int.MaxValue ? 1 : item.pre_sequence + 1)
                  && item.post_timestamp >= Math.Max(item.pre_timestamp + 1, item.simulation_ms_before)
                  && item.post_timestamp <= Math.Max(item.pre_timestamp + 1, item.simulation_ms_after)
                : item.post_sequence == item.pre_sequence && item.post_timestamp == item.pre_timestamp;
            item.pass = item.accepted == expectedAccepted
                && rejection.Kind == expectedKind && rejection.FsmReason == expectedReason
                && item.post_task_phase_value == expectedPhase && versionValid;
            item.actual = "accepted=" + item.accepted + "; Kind=" + item.rejection_kind
                + "; FsmReason=" + item.fsm_reason + "; phase=" + item.post_task_phase_value
                + "; sequence=" + item.post_sequence + "; timestamp=" + item.post_timestamp;
        }
        catch (Exception ex)
        {
            item.error = ex.GetType().Name + ": " + ex.Message;
            item.actual = "exception=" + item.error;
            item.pass = false;
        }
        if (!item.pass) failedCount++;
        string json = JsonUtility.ToJson(item);
        File.AppendAllText(RawPath(), json + Environment.NewLine);
        Debug.Log("[FSM-L2] CASE " + json);
    }

    private static void Finish(string reason, int exitCode)
    {
        SessionState.SetBool(ActiveKey, false);
        if (attached) { EditorApplication.update -= Tick; attached = false; }
        string status = "utc=" + DateTime.UtcNow.ToString("o") + Environment.NewLine
            + "room=" + SessionState.GetString(RoomKey, "") + Environment.NewLine
            + "mode=" + Mode() + Environment.NewLine
            + "reason=" + reason + Environment.NewLine
            + "failed_cases=" + failedCount + Environment.NewLine
            + "exit_code=" + exitCode + Environment.NewLine;
        File.WriteAllText(StatusPath(), status);
        Debug.Log("[FSM-L2] FINISH " + status.Replace(Environment.NewLine, " "));
        EditorApplication.Exit(exitCode);
    }

    private static string AttemptName()
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "-fsmL2Attempt") return args[i + 1];
        return "02";
    }

    private static string Mode()
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "-fsmL2Mode") return args[i + 1];
        return "shared";
    }

    private static string RawPath() => Path.GetFullPath(Path.Combine(Application.dataPath,
        "../Docs/paper1/FSM-Validation/level2_evidence/probe_attempt" + AttemptName() + ".jsonl"));
    private static string StatusPath() => Path.GetFullPath(Path.Combine(Application.dataPath,
        "../Docs/paper1/FSM-Validation/level2_evidence/probe_attempt" + AttemptName() + "_status.txt"));
    private static string ConfirmPath() => Path.GetFullPath(Path.Combine(Application.dataPath,
        "../Docs/paper1/FSM-Validation/level2_evidence/probe_attempt" + AttemptName() + "_confirm.json"));
}
#endif
