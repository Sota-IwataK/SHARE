using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

/// <summary>Opt-in, local-only measurement. No Photon runner or ROS publisher is created here.</summary>
public sealed class SharedMREvaluationProbe : MonoBehaviour
{
    [Serializable]
    private sealed class PoseSample
    {
        public float x, y, z, qx, qy, qz, qw;
    }

    [Serializable]
    private sealed class MeasurementEvent
    {
        public string run_id, session_id, client_id, event_type, state_hash, task_phase;
        public string ownership, object_id, condition, peer_id;
        public string requested_session_id, reject_reason, task_id;
        public long sequence, monotonic_timestamp_ns;
        public PoseSample object_pose;
        public double network_rtt_ms = -1d;
        public double frame_time_ms = -1d;
    }

    private struct PendingPing
    {
        public long SentAtNs;
        public string SessionId;
    }

    public static SharedMREvaluationProbe Active { get; private set; }
    private readonly Dictionary<int, PendingPing> pendingPings = new Dictionary<int, PendingPing>();
    private readonly Dictionary<string, int> poseVersions = new Dictionary<string, int>();
    private StreamWriter writer;
    private PhotonFusionSharedRoomBootstrap bootstrap;
    private string clientId;
    private string soloRunId;
    private string previousSessionId;
    private int lastStateSequence = int.MinValue;
    private int lastPlayerCount = -1;
    private int nextPingId;
    private float nextSampleTime;
    private float nextPingTime;
    private float nextFlushTime;
    private bool previouslyJoined;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void StartWhenRequested()
    {
        bool requested = false;
#if SHARE_EVALUATION_BUILD
        requested = true;
#endif
        foreach (string arg in Environment.GetCommandLineArgs())
            if (arg == "-share-evaluation") requested = true;
        if (!requested) return;
        GameObject probeObject = new GameObject("SHARE Evaluation Probe");
        DontDestroyOnLoad(probeObject);
        probeObject.AddComponent<SharedMREvaluationProbe>();
    }

    private void Awake()
    {
        if (Active != null) { Destroy(gameObject); return; }
        Active = this;
        string prefix = "PREJOIN-";
#if SHARE_EVALUATION_SOLO
        prefix = "C0-";
#endif
        foreach (string arg in Environment.GetCommandLineArgs())
            if (arg == "-share-evaluation-condition=C0") prefix = "C0-";
        soloRunId = prefix + Guid.NewGuid().ToString("N");
        clientId = HashText(SystemInfo.deviceUniqueIdentifier).Substring(0, 12);
        try
        {
            string directory = Path.Combine(Application.persistentDataPath, "share_evaluation");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, soloRunId + "_" + clientId + ".jsonl");
            writer = new StreamWriter(path, false, new UTF8Encoding(false), 65536);
            UnityEngine.Debug.Log("[SharedMREvaluationProbe] local_log=" + path);
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[SharedMREvaluationProbe] disabled: " + ex.Message);
            Active = null;
            enabled = false;
            return;
        }
        Write(NewEvent("probe_started", -1));
    }

    private void Update()
    {
        if (writer == null) return;
        if (bootstrap == null)
            bootstrap = FindFirstObjectByType<PhotonFusionSharedRoomBootstrap>();
        MeasurementEvent frame = NewEvent("frame", -1);
        frame.frame_time_ms = Time.unscaledDeltaTime * 1000.0;
        Write(frame);
        if (Time.unscaledTime >= nextSampleTime)
        {
            nextSampleTime = Time.unscaledTime + 0.1f;
            SampleConnection();
            SampleState();
            SampleObjects();
        }
        if (Time.unscaledTime >= nextPingTime)
        {
            nextPingTime = Time.unscaledTime + 1f;
            SendPing();
        }
        if (writer != null && Time.unscaledTime >= nextFlushTime)
        {
            nextFlushTime = Time.unscaledTime + 1f;
            try { writer.Flush(); }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[SharedMREvaluationProbe] flush failed: " + ex.Message);
                Active = null;
                enabled = false;
                try { writer.Dispose(); } catch { /* control path must remain unaffected */ }
                writer = null;
            }
        }
    }

    private void SampleConnection()
    {
        bool joined = bootstrap != null && bootstrap.IsRunning;
        if (joined != previouslyJoined)
        {
            Write(NewEvent(joined ? (lastPlayerCount < 0 ? "connection_joined"
                : "connection_recovered") : "connection_lost", -1));
            previouslyJoined = joined;
        }
#if FUSION_WEAVER && FUSION2
        if (joined && bootstrap.Runner != null)
        {
            int count = 0;
            foreach (PlayerRef _ in bootstrap.Runner.ActivePlayers) count++;
            if (count != lastPlayerCount)
            {
                MeasurementEvent item = NewEvent("player_count", count);
                Write(item);
                lastPlayerCount = count;
            }
        }
#endif
    }

    private void SampleState()
    {
        if (!SharedTeamControlStateNetwork.TryRead(out SharedControlState state)) return;
        string sessionId = SessionId();
        if (sessionId == previousSessionId && state.sequence == lastStateSequence) return;
        previousSessionId = sessionId;
        lastStateSequence = state.sequence;
        MeasurementEvent item = NewEvent("state_observation", state.sequence);
        item.task_phase = state.task_phase.ToString();
        item.ownership = state.owner_type + "/" + state.owner_id;
        item.state_hash = HashText(state.target_id + "|" + (int)state.owner_type + "|"
            + state.owner_id + "|" + (int)state.task_phase);
        Write(item);
    }

    private void SampleObjects()
    {
#if FUSION_WEAVER && FUSION2
        if (bootstrap == null || !bootstrap.IsRunning) return;
        foreach (NetworkedSharedSceneObject obj in FindObjectsByType<NetworkedSharedSceneObject>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (obj == null || obj.Object == null || obj.Runner == null) continue;
            string id = obj.Object.Id.ToString();
            int version = obj.NetworkPoseVersion;
            if (poseVersions.TryGetValue(id, out int oldVersion) && oldVersion == version) continue;
            poseVersions[id] = version;
            Vector3 p = obj.NetworkPosition;
            Quaternion q = obj.NetworkRotation;
            MeasurementEvent item = NewEvent("object_pose", version);
            item.object_id = id;
            item.object_pose = new PoseSample
            {
                x = p.x, y = p.y, z = p.z, qx = q.x, qy = q.y, qz = q.z, qw = q.w
            };
            Write(item);
        }
#endif
    }

    private void SendPing()
    {
#if FUSION_WEAVER && FUSION2
        // Expire requests even while the runner is disconnected.
        var expired = new List<int>();
        foreach (KeyValuePair<int, PendingPing> pair in pendingPings)
            if (MonotonicNs() - pair.Value.SentAtNs > 5000000000L) expired.Add(pair.Key);
        foreach (int expiredId in expired)
        {
            MeasurementEvent timeout = NewEvent("ping_timeout", expiredId);
            timeout.session_id = pendingPings[expiredId].SessionId;
            Write(timeout);
            pendingPings.Remove(expiredId);
        }
        SharedTeamControlStateNetwork control = SharedTeamControlStateNetwork.Instance;
        if (control == null || control.Object == null || control.Runner == null
            || !control.Runner.IsRunning || lastPlayerCount < 2) return;
        int id = ++nextPingId;
        pendingPings[id] = new PendingPing { SentAtNs = MonotonicNs(), SessionId = SessionId() };
        Write(NewEvent("ping_sent", id));
        control.SendEvaluationPing(id);
#endif
    }

    public void RecordPingAck(int responderId, int requestId)
    {
        if (!pendingPings.TryGetValue(requestId, out PendingPing ping)) return;
        MeasurementEvent item = NewEvent("ping_ack", requestId);
        item.session_id = ping.SessionId;
        item.peer_id = responderId.ToString();
        item.network_rtt_ms = (MonotonicNs() - ping.SentAtNs) / 1000000.0;
        Write(item);
        pendingPings.Remove(requestId);
    }

    public void RecordSessionDiagnostic(string requestedSessionId, string reason,
        long sourceSequence)
    {
        MeasurementEvent item = NewEvent("session_diagnostic", sourceSequence);
        item.requested_session_id = requestedSessionId;
        item.reject_reason = reason;
        Write(item);
    }

    /// <summary>Call from a designated task recorder in an isolated Phase B build.</summary>
    public static void MarkTaskEvent(string eventType, string taskId)
    {
        SharedMREvaluationProbe probe = Active;
        if (probe == null || string.IsNullOrWhiteSpace(taskId)) return;
        switch (eventType)
        {
            case "task_start": case "task_end": case "wait_start": case "wait_end":
            case "task_success": case "task_failure": case "coordination_error":
                MeasurementEvent item = probe.NewEvent(eventType, -1);
                item.task_id = taskId;
                probe.Write(item);
                break;
        }
    }

    private MeasurementEvent NewEvent(string eventType, long sequence)
    {
        string runId = bootstrap != null && bootstrap.SharedModeSelected
            ? bootstrap.DebugRoomName : soloRunId;
        return new MeasurementEvent
        {
            run_id = runId, session_id = SessionId(), client_id = clientId,
            event_type = eventType, sequence = sequence,
            monotonic_timestamp_ns = MonotonicNs(), state_hash = string.Empty,
            task_phase = string.Empty, ownership = string.Empty,
            object_id = string.Empty, peer_id = string.Empty,
            condition = runId.StartsWith("C0-") ? "C0" :
                runId.StartsWith("C1-") ? "C1" :
                runId.StartsWith("C2-") ? "C2" :
                runId.StartsWith("C3-") ? "C3" :
                runId.StartsWith("B_BASIC-") ? "B_BASIC" :
                runId.StartsWith("B_COORDINATION-") ? "B_COORDINATION" : "UNASSIGNED"
        };
    }

    private string SessionId()
    {
        if (ManualHandoverSessionNetwork.TryReadLifecycle(
            out ManualHandoverSessionLifecycleSnapshot lifecycle) && lifecycle.HasRetainedSession)
            return lifecycle.RetainedSession.Session.CoordinationSessionId;
        return bootstrap != null && bootstrap.SharedModeSelected
            ? bootstrap.DebugRoomName : soloRunId;
    }

    private static string HashText(string value)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty));
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    private static long MonotonicNs()
    {
        long ticks = Stopwatch.GetTimestamp();
        long frequency = Stopwatch.Frequency;
        return ticks / frequency * 1000000000L
            + (ticks % frequency) * 1000000000L / frequency;
    }

    private void Write(MeasurementEvent item)
    {
        if (writer == null) return;
        try
        {
            string json = JsonUtility.ToJson(item);
            // JsonUtility may omit a null reference on some Unity backends.
            if (item.object_pose == null && !json.Contains("\"object_pose\""))
                json = json.Insert(json.Length - 1, ",\"object_pose\":null");
            writer.WriteLine(json);
        }
        catch (Exception ex)
        {
            UnityEngine.Debug.LogWarning("[SharedMREvaluationProbe] logging stopped: " + ex.Message);
            Active = null;
            enabled = false;
            try { writer.Dispose(); } catch { /* control path must remain unaffected */ }
            writer = null;
        }
    }

    private void OnDestroy()
    {
        if (Active == this) Active = null;
        if (writer == null) return;
        try { writer.Flush(); writer.Dispose(); }
        catch (Exception ex)
        { UnityEngine.Debug.LogWarning("[SharedMREvaluationProbe] close failed: " + ex.Message); }
        writer = null;
    }
}
