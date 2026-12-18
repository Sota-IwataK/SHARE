#if UNITY_EDITOR && FUSION_WEAVER && FUSION2

using System;
using System.IO;
using System.Text.RegularExpressions;
using Fusion;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Resumed Level 2 probe: only FT-B02 and L2-N01 on a non-authority Shared peer.</summary>
[InitializeOnLoad]
public static class FSMLevel2RemainingAuthorityProbe
{
    private const string Prefix = "FSMLevel2RemainingAuthorityProbe.";
    private const string ActiveKey = Prefix + "Active";
    private const string StartedKey = Prefix + "Started";
    private const string StartTimeKey = Prefix + "StartTime";
    private const string RoomKey = Prefix + "Room";
    private const double TimeoutSeconds = 90.0;
    private static bool attached;
    private static bool resultReady;
    private static bool resultOk;
    private static string resultReason = "NOT_OBSERVED";
    private static string resultError = "";
    private static NetworkRunner runner;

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
        public int pre_task_phase_value;
        public int pre_sequence;
        public long pre_timestamp;
        public string request;
        public bool accepted;
        public string rejection_kind;
        public string fsm_reason;
        public int post_task_phase_value;
        public int post_sequence;
        public long post_timestamp;
        public string expected;
        public string actual;
        public bool pass;
        public string error;
    }

    [Serializable]
    private sealed class ConnectionStatus
    {
        public string utc_timestamp;
        public string room;
        public bool start_game_result_observed;
        public bool start_game_ok;
        public string shutdown_reason;
        public string error_message;
        public bool runner_is_running;
        public string game_mode;
        public string local_player;
        public string state_authority;
        public bool has_state_authority;
        public string result;
        public string reason;
    }

    static FSMLevel2RemainingAuthorityProbe()
    {
        if (SessionState.GetBool(ActiveKey, false)) Attach();
    }

    public static void Run()
    {
        if (File.Exists(ResultsPath()) || File.Exists(StatusPath()))
            throw new InvalidOperationException("Resume evidence already exists; refusing to overwrite it.");
        string room = GetArgValue("-fsmL2ResumeRoom");
        if (string.IsNullOrEmpty(room)) throw new InvalidOperationException("Missing -fsmL2ResumeRoom");
        Directory.CreateDirectory(Path.GetDirectoryName(ResultsPath()));
        SessionState.SetBool(ActiveKey, true);
        SessionState.SetBool(StartedKey, false);
        SessionState.SetFloat(StartTimeKey, (float)EditorApplication.timeSinceStartup);
        SessionState.SetString(RoomKey, room);
        EditorSceneManager.OpenScene("Assets/Scenes/main.unity", OpenSceneMode.Single);
        Attach();
        Debug.Log("[FSM-L2-REMAINING] START room=" + room);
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
        if (elapsed > TimeoutSeconds) { Finish("timeout", false, null); return; }
        if (!EditorApplication.isPlaying) return;
        if (!SessionState.GetBool(StartedKey, false))
        {
            SessionState.SetBool(StartedKey, true);
            StartShared();
            return;
        }
        if (!resultReady) return;
        if (!resultOk) { Finish("StartGame failed", false, null); return; }
        if (runner == null || !runner.IsRunning) { Finish("runner stopped", false, null); return; }
        SharedTeamControlStateNetwork control = SharedTeamControlStateNetwork.Instance;
        if (control == null || control.Object == null || !control.Object.Id.IsValid) return;
        if (control.Runner != runner) { Finish("scene object runner mismatch", false, control); return; }
        if (control.HasStateAuthority)
        {
            Finish("local peer has State Authority; no non-authority case executed", false, control);
            return;
        }
        if (control.TaskPhaseValue != (int)TaskPhase.Independent)
        {
            Finish("PRE phase is not Independent; no case executed", false, control);
            return;
        }
        bool first = RunCase("FT-B02", control);
        bool second = RunCase("L2-N01", control);
        Finish("two non-authority requests observed", first && second, control);
    }

    private static async void StartShared()
    {
        try
        {
            PhotonFusionSharedRoomBootstrap bootstrap =
                UnityEngine.Object.FindFirstObjectByType<PhotonFusionSharedRoomBootstrap>();
            if (bootstrap == null) throw new InvalidOperationException("Main-scene bootstrap missing");
            runner = bootstrap.GetComponent<NetworkRunner>();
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
            Debug.Log("[FSM-L2-REMAINING] START_GAME room=" + SessionState.GetString(RoomKey, ""));
            StartGameResult result = await runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Shared,
                SessionName = SessionState.GetString(RoomKey, ""),
                PlayerCount = bootstrap.maxPlayers,
                Scene = sceneInfo,
                SceneManager = sceneManager,
                ObjectProvider = objectProvider
            });
            resultOk = result.Ok;
            resultReason = result.ShutdownReason.ToString();
            resultError = Redact(result.ErrorMessage);
            resultReady = true;
            Debug.Log("[FSM-L2-REMAINING] START_RESULT ok=" + resultOk + " reason=" + resultReason);
        }
        catch (Exception ex)
        {
            resultOk = false;
            resultReason = "Exception";
            resultError = Redact(ex.GetType().Name + ": " + ex.Message);
            resultReady = true;
            Debug.LogError("[FSM-L2-REMAINING] START_EXCEPTION " + resultError);
        }
    }

    private static bool RunCase(string id, SharedTeamControlStateNetwork control)
    {
        Observation item = new Observation
        {
            test_id = id,
            utc_timestamp = DateTime.UtcNow.ToString("o"),
            room = SessionState.GetString(RoomKey, ""),
            object_id = control.Object.Id.ToString(),
            local_player = runner.LocalPlayer.ToString(),
            state_authority = control.Object.StateAuthority.ToString(),
            has_state_authority = control.HasStateAuthority,
            pre_task_phase_value = control.TaskPhaseValue,
            pre_sequence = control.SequenceValue,
            pre_timestamp = control.SharedTimestampValue,
            request = TaskPhase.Preparing.ToString(),
            expected = "accepted=False; Kind=NoStateAuthority; FsmReason=None; all Networked fields unchanged"
        };
        try
        {
            CoordinationInputSnapshot inputs = new CoordinationInputSnapshot(
                true, true, true, true, true, true, true, true);
            item.accepted = control.TryRequestTaskPhaseTransition(TaskPhase.Preparing, inputs,
                out AuthoritativeTransitionRejection rejection);
            item.rejection_kind = rejection.Kind.ToString();
            item.fsm_reason = rejection.FsmReason.ToString();
            item.post_task_phase_value = control.TaskPhaseValue;
            item.post_sequence = control.SequenceValue;
            item.post_timestamp = control.SharedTimestampValue;
            item.pass = !item.has_state_authority && !item.accepted
                && rejection.Kind == AuthoritativeTransitionRejectionKind.NoStateAuthority
                && rejection.FsmReason == CoordinationTransitionRejectionReason.None
                && item.pre_task_phase_value == 0
                && item.post_task_phase_value == item.pre_task_phase_value
                && item.post_sequence == item.pre_sequence
                && item.post_timestamp == item.pre_timestamp;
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
        File.AppendAllText(ResultsPath(), JsonUtility.ToJson(item) + Environment.NewLine);
        Debug.Log("[FSM-L2-REMAINING] CASE id=" + id + " pass=" + item.pass);
        return item.pass;
    }

    private static string Redact(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        value = Regex.Replace(value, @"\b[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\b", "[REDACTED_ID]");
        return Regex.Replace(value, @"\b[0-9a-fA-F]{32}\b", "[REDACTED_ID]");
    }

    private static void Finish(string reason, bool success, SharedTeamControlStateNetwork control)
    {
        SessionState.SetBool(ActiveKey, false);
        if (attached) { EditorApplication.update -= Tick; attached = false; }
        bool running = runner != null && runner.IsRunning;
        bool objectExists = control != null && control.Object != null && control.Object.Id.IsValid;
        ConnectionStatus status = new ConnectionStatus
        {
            utc_timestamp = DateTime.UtcNow.ToString("o"),
            room = SessionState.GetString(RoomKey, ""),
            start_game_result_observed = resultReady,
            start_game_ok = resultOk,
            shutdown_reason = resultReason,
            error_message = resultError,
            runner_is_running = running,
            game_mode = running ? runner.GameMode.ToString() : "NOT_RUNNING",
            local_player = running ? runner.LocalPlayer.ToString() : "NOT_JOINED",
            state_authority = objectExists ? control.Object.StateAuthority.ToString() : "NOT_OBSERVED",
            has_state_authority = objectExists && control.HasStateAuthority,
            result = success ? "PASS" : "BLOCKED",
            reason = reason
        };
        File.WriteAllText(StatusPath(), JsonUtility.ToJson(status, true) + Environment.NewLine);
        Debug.Log("[FSM-L2-REMAINING] FINISH result=" + status.result + " reason=" + reason);
        EditorApplication.Exit(success ? 0 : 3);
    }

    private static string GetArgValue(string key)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == key) return args[i + 1];
        return "";
    }

    private static string ResultsPath() => Path.GetFullPath(Path.Combine(Application.dataPath,
        "../Docs/paper1/FSM-Validation/level2_evidence/resume_20260928_1524/remaining_case_evidence.jsonl"));
    private static string StatusPath() => Path.GetFullPath(Path.Combine(Application.dataPath,
        "../Docs/paper1/FSM-Validation/level2_evidence/resume_20260928_1524/remaining_case_status.json"));
}
#endif
