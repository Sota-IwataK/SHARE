#if UNITY_EDITOR && FUSION_WEAVER && FUSION2

using System;
using System.IO;
using System.Text.RegularExpressions;
using Fusion;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Connection-only Shared preflight; it issues no FSM request.</summary>
[InitializeOnLoad]
public static class FSMLevel2SharedConnectionPreflight
{
    private const string KeyPrefix = "FSMLevel2SharedConnectionPreflight.";
    private const string ActiveKey = KeyPrefix + "Active";
    private const string StartedKey = KeyPrefix + "Started";
    private const string StartTimeKey = KeyPrefix + "StartTime";
    private const string RoomKey = KeyPrefix + "Room";
    private const string ScenePath = "Assets/Scenes/main.unity";
    private const double TimeoutSeconds = 90.0;
    private static bool attached;
    private static bool startResultReady;
    private static bool startResultOk;
    private static string shutdownReason = "NOT_OBSERVED";
    private static string errorMessage = "";
    private static NetworkRunner runner;

    [Serializable]
    private sealed class Observation
    {
        public string utc_timestamp;
        public string room;
        public string game_mode_requested;
        public bool start_game_result_observed;
        public bool start_game_ok;
        public string shutdown_reason;
        public string error_message;
        public bool runner_exists;
        public bool runner_is_running;
        public string runner_game_mode;
        public string session_name;
        public string local_player;
        public string object_id;
        public bool has_state_authority;
        public string object_state_authority;
        public string result;
        public string reason;
    }

    static FSMLevel2SharedConnectionPreflight()
    {
        if (SessionState.GetBool(ActiveKey, false)) Attach();
    }

    public static void Run()
    {
        string output = OutputPath();
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        if (File.Exists(output)) throw new InvalidOperationException("Evidence already exists: " + output);
        SessionState.SetBool(ActiveKey, true);
        SessionState.SetBool(StartedKey, false);
        SessionState.SetFloat(StartTimeKey, (float)EditorApplication.timeSinceStartup);
        SessionState.SetString(RoomKey, "P1L2-CONNECT-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Attach();
        Debug.Log("[FSM-L2-CONNECT] START room=" + SessionState.GetString(RoomKey, ""));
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
        if (elapsed > TimeoutSeconds) { Finish("timeout", false); return; }
        if (!EditorApplication.isPlaying) return;

        if (!SessionState.GetBool(StartedKey, false))
        {
            SessionState.SetBool(StartedKey, true);
            StartShared();
            return;
        }
        if (!startResultReady) return;
        if (!startResultOk) { Finish("StartGame returned failure", false); return; }
        if (runner == null || !runner.IsRunning) { Finish("StartGame succeeded but runner stopped", false); return; }

        SharedTeamControlStateNetwork control = SharedTeamControlStateNetwork.Instance;
        if (control == null || control.Object == null || !control.Object.Id.IsValid) return;
        if (control.Runner != runner) { Finish("scene object runner mismatch", false); return; }
        Finish("Joined Shared room and observed scene State Authority", true);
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
            Debug.Log("[FSM-L2-CONNECT] START_GAME room=" + SessionState.GetString(RoomKey, ""));
            StartGameResult result = await runner.StartGame(new StartGameArgs
            {
                GameMode = GameMode.Shared,
                SessionName = SessionState.GetString(RoomKey, ""),
                PlayerCount = bootstrap.maxPlayers,
                Scene = sceneInfo,
                SceneManager = sceneManager,
                ObjectProvider = objectProvider
            });
            startResultOk = result.Ok;
            shutdownReason = result.ShutdownReason.ToString();
            errorMessage = Redact(result.ErrorMessage);
            startResultReady = true;
            Debug.Log("[FSM-L2-CONNECT] START_RESULT ok=" + result.Ok
                + " shutdownReason=" + shutdownReason + " error=" + errorMessage);
        }
        catch (Exception ex)
        {
            shutdownReason = "Exception";
            errorMessage = Redact(ex.GetType().Name + ": " + ex.Message);
            startResultReady = true;
            startResultOk = false;
            Debug.LogError("[FSM-L2-CONNECT] START_EXCEPTION " + errorMessage);
        }
    }

    private static string Redact(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        value = Regex.Replace(value, @"\b[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\b", "[REDACTED_ID]");
        return Regex.Replace(value, @"\b[0-9a-fA-F]{32}\b", "[REDACTED_ID]");
    }

    private static void Finish(string reason, bool success)
    {
        SessionState.SetBool(ActiveKey, false);
        if (attached) { EditorApplication.update -= Tick; attached = false; }
        SharedTeamControlStateNetwork control = SharedTeamControlStateNetwork.Instance;
        bool runnerExists = runner != null;
        bool runnerRunning = runnerExists && runner.IsRunning;
        bool objectExists = control != null && control.Object != null && control.Object.Id.IsValid;
        Observation item = new Observation
        {
            utc_timestamp = DateTime.UtcNow.ToString("o"),
            room = SessionState.GetString(RoomKey, ""),
            game_mode_requested = GameMode.Shared.ToString(),
            start_game_result_observed = startResultReady,
            start_game_ok = startResultOk,
            shutdown_reason = shutdownReason,
            error_message = errorMessage,
            runner_exists = runnerExists,
            runner_is_running = runnerRunning,
            runner_game_mode = runnerRunning ? runner.GameMode.ToString() : "NOT_RUNNING",
            session_name = runnerRunning && runner.SessionInfo != null ? runner.SessionInfo.Name : "NOT_JOINED",
            local_player = runnerRunning ? runner.LocalPlayer.ToString() : "NOT_JOINED",
            object_id = objectExists ? control.Object.Id.ToString() : "NOT_OBSERVED",
            has_state_authority = objectExists && control.HasStateAuthority,
            object_state_authority = objectExists ? control.Object.StateAuthority.ToString() : "NOT_OBSERVED",
            result = success ? "PASS" : "BLOCKED",
            reason = reason
        };
        string json = JsonUtility.ToJson(item, true);
        File.WriteAllText(OutputPath(), json + Environment.NewLine);
        Debug.Log("[FSM-L2-CONNECT] FINISH result=" + item.result + " reason=" + reason);
        EditorApplication.Exit(success ? 0 : 3);
    }

    private static string OutputPath() => Path.GetFullPath(Path.Combine(Application.dataPath,
        "../Docs/paper1/FSM-Validation/level2_evidence/resume_20260928_1524/photon_shared_preflight.json"));
}
#endif
