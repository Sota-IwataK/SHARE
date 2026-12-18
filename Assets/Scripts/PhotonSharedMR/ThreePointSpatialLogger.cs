using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.XR;
#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

/// <summary>Passive, default-off 10 Hz capture. Never starts Photon/ROS or changes a pose.</summary>
public sealed class ThreePointSpatialLogger : MonoBehaviour
{
    public enum CaptureRole { QuestA, QuestB }
    public bool enableMeasurement;
    public bool beginOnStart;
    public CaptureRole role;
    public string runId, sessionId, positionId, sourceId, sourceSessionId, objectId;
    public string measurementPointId, targetNetworkObjectId;
    public Transform centerEye;
    public bool centerEyeBindingVerified;
    public TMP_Text measurementHud;
    [Range(1, 10)] public float sampleHz = 10;
    public float localStaleSeconds = .75f;
    public DetectedBottlePoseSubscriber localDetection;

    private StreamWriter writer;
    private NetworkedSharedSceneObject bottle;
    private NetworkUserAvatar operatorA;
    private double nextSample, nextResolve, nextFlush, lastHeadBufferAdvance;
    private int lastHeadTick = int.MinValue;
    private long captureIndex;
    private string observedToken;
    private long observedTokenUtcNs;
    public string OutputPath { get; private set; }
    public string StatusText { get; private set; } = "OFF";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] Columns = (
        "schema_version,data_kind,run_id,session_id,position_id,role,capture_index,capture_utc_ns,monotonic_timestamp_ns,"
        + "source_id,source_session_id,object_id,network_object_id,sample_id,source_stamp_ns,source_frame,measurement_point_id,"
        + "valid,invalid_reason,head_source,head_binding_verified,head_snapshot_tick,bottle_snapshot_tick,buffer_age_ms,"
        + "head_x,head_y,head_z,head_qx,head_qy,head_qz,head_qw,"
        + "bottle_x,bottle_y,bottle_z,bottle_qx,bottle_qy,bottle_qz,bottle_qw,"
        + "display_x,display_y,display_z,display_qx,display_qy,display_qz,display_qw,"
        + "local_mr_x,local_mr_y,local_mr_z,local_source_stamp_ns,local_age_ms,"
        + "raw_x,raw_y,raw_z,position_scale,display_offset_x,display_offset_y,display_offset_z,"
        + "canonical_source_id,canonical_session_id,canonical_object_id,bottle_origin,detection_state,has_state_authority,network_pose_version,"
        + "first_observed_utc_ns,capture_read_ms").Split(',');

    private void Start()
    { if (enableMeasurement && beginOnStart) BeginMeasurement(); }

    public void SetTargetNetworkObjectId(string value) { if (writer == null) targetNetworkObjectId = value.Trim(); }
    public void SetPositionId(string value) { if (writer == null) positionId = value.Trim(); }
    public void EndMeasurement() { Close(); StatusText = "STOPPED"; }

    public void BeginMeasurement()
    {
        if (!enableMeasurement || writer != null) return;
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(sessionId)
            || string.IsNullOrWhiteSpace(positionId) || string.IsNullOrWhiteSpace(sourceId)
            || string.IsNullOrWhiteSpace(sourceSessionId) || string.IsNullOrWhiteSpace(objectId)
            || string.IsNullOrWhiteSpace(measurementPointId) || string.IsNullOrWhiteSpace(targetNetworkObjectId))
        { StopWithError("CONFIGURATION_BLOCKED: identifiers required"); return; }
        try
        {
            string directory = Path.Combine(Application.persistentDataPath, "ThreePointSpatial");
            Directory.CreateDirectory(directory);
            OutputPath = Path.Combine(directory, role + "_" + Guid.NewGuid().ToString("N") + ".csv");
            writer = new StreamWriter(OutputPath, false, new UTF8Encoding(false), 65536);
            writer.WriteLine(string.Join(",", Columns));
            enabled = true;
            nextSample = nextResolve = nextFlush = 0;
            Debug.Log("[ThreePointSpatialLogger] local_csv=" + OutputPath);
        }
        catch (Exception ex) { StopWithError(ex.Message); }
    }

    private void LateUpdate()
    {
        if (!enableMeasurement) { Close(); return; }
        if (writer == null) return;
        double now = Time.realtimeSinceStartupAsDouble;
        if (now < nextSample) return;
        nextSample = now + 1d / Mathf.Clamp(sampleHz, 1f, 10f);
        try
        {
            if (now >= nextResolve) { nextResolve = now + 1; ResolveReferences(); }
            Capture(now);
            if (now >= nextFlush) { nextFlush = now + 1; writer.Flush(); }
        }
        catch (Exception ex) { StopWithError(ex.Message); }
    }

    private void ResolveReferences()
    {
        if (role == CaptureRole.QuestA && localDetection == null)
            localDetection = FindFirstObjectByType<DetectedBottlePoseSubscriber>();
#if FUSION_WEAVER && FUSION2
        bottle = null;
        foreach (NetworkedSharedSceneObject item in FindObjectsByType<NetworkedSharedSceneObject>(FindObjectsSortMode.None))
            if (item.Object != null && item.Object.Id.ToString() == targetNetworkObjectId)
            { if (bottle != null) { bottle = null; break; } bottle = item; }
        operatorA = null;
        foreach (NetworkUserAvatar item in FindObjectsByType<NetworkUserAvatar>(FindObjectsSortMode.None))
            if (item.IsNetworkStateReady && item.Object != null && item.ParticipantId == SharedMRParticipantId.User1)
            { if (operatorA != null) { operatorA = null; break; } operatorA = item; }
#endif
    }

    private void Capture(double now)
    {
        long workStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var row = new Dictionary<string, string> {
            {"schema_version", "1"}, {"data_kind", "measured"}, {"run_id", runId}, {"session_id", sessionId},
            {"position_id", positionId}, {"role", role.ToString()},
            {"capture_index", (++captureIndex).ToString(Invariant)},
            {"capture_utc_ns", UtcNs().ToString(Invariant)},
            {"monotonic_timestamp_ns", ((long)(now * 1e9)).ToString(Invariant)},
            {"source_id", sourceId}, {"source_session_id", sourceSessionId}, {"object_id", objectId},
            {"measurement_point_id", measurementPointId},
            {"head_binding_verified", centerEyeBindingVerified ? "true" : "false"}
        };
        var reasons = new List<string>();
        Vector3 h = Vector3.zero, p = Vector3.zero;
        Quaternion hq = Quaternion.identity;
        bool hasHead = false, hasBottle = false;
        long stamp = 0;
#if FUSION_WEAVER && FUSION2
        if (bottle == null || bottle.Object == null || bottle.Runner == null || !bottle.Runner.IsRunning
            || !bottle.gameObject.activeInHierarchy) reasons.Add("BOTTLE_UNAVAILABLE");
        else
        {
            row["network_object_id"] = bottle.Object.Id.ToString();
            row["bottle_origin"] = bottle.SharedOrigin.ToString();
            row["detection_state"] = bottle.DetectionVisualState.ToString();
            row["has_state_authority"] = bottle.HasLocalStateAuthority ? "true" : "false";
            if (role == CaptureRole.QuestB && bottle.HasLocalStateAuthority)
                reasons.Add("QUEST_B_IS_BOTTLE_AUTHORITY_NOT_RECEIVER");
            if (bottle.SharedOrigin == SharedBottleOrigin.Manual) reasons.Add("NOT_A_REALSENSE_BOTTLE");
            if (bottle.DetectionVisualState == PhotonSharedBottleDetectionVisualState.Stale
                || bottle.DetectionVisualState == PhotonSharedBottleDetectionVisualState.Lost)
                reasons.Add("STALE_OR_LOST_BOTTLE");
            p = bottle.NetworkPosition;
            Quaternion pq = bottle.NetworkRotation;
            stamp = bottle.SharedSourceTimestampType == SharedTimestampSource.RosHeader ? bottle.SharedSourceTimestamp : 0;
            if (bottle.HasCanonicalBottleIdentity)
            {
                row["canonical_source_id"] = bottle.CanonicalSourceIdValue.ToString();
                row["canonical_session_id"] = bottle.CanonicalSessionIdValue.ToString();
                row["canonical_object_id"] = bottle.CanonicalObjectIdValue.ToString(Invariant);
                row["source_frame"] = bottle.CanonicalFrameIdValue.ToString();
                if (stamp == 0)
                    stamp = (long)bottle.CanonicalObservationStampSecValue * 1000000000L
                        + bottle.CanonicalObservationStampNanosecValue;
            }
            if (role == CaptureRole.QuestB)
            {
                if (bottle.TryGetSnapshotsBuffers(out _, out NetworkBehaviourBuffer bt, out _))
                {
                    p = bottle.GetPropertyReader<Vector3>(nameof(bottle.NetworkPosition)).Read(bt);
                    pq = bottle.GetPropertyReader<Quaternion>(nameof(bottle.NetworkRotation)).Read(bt);
                    int sourceKind = bottle.GetPropertyReader<int>(nameof(bottle.TelemetryTimestampTypeValue)).Read(bt);
                    stamp = sourceKind == (int)SharedTimestampSource.RosHeader
                        ? bottle.GetPropertyReader<long>(nameof(bottle.TelemetrySourceTimestampValue)).Read(bt) : 0;
                    if (stamp == 0 && bottle.HasCanonicalBottleIdentity)
                        stamp = (long)bottle.GetPropertyReader<int>(nameof(bottle.CanonicalObservationStampSecValue)).Read(bt)
                            * 1000000000L + bottle.GetPropertyReader<uint>(nameof(bottle.CanonicalObservationStampNanosecValue)).Read(bt);
                    row["bottle_snapshot_tick"] = bt.Tick.Raw.ToString(Invariant);
                }
                else reasons.Add("BOTTLE_SNAPSHOT_UNAVAILABLE");
            }
            Put(row, "bottle", p); PutRotation(row, "bottle", pq);
            Put(row, "display", bottle.transform.position); PutRotation(row, "display", bottle.transform.rotation);
            row["network_pose_version"] = bottle.NetworkPoseVersion.ToString(Invariant);
            hasBottle = ThreePointSpatialMath.IsFinite(p);
            if (!hasBottle) reasons.Add("NONFINITE_BOTTLE");
        }
        if (operatorA == null || operatorA.Runner == null || !operatorA.Runner.IsRunning)
            reasons.Add("USER1_UNAVAILABLE");
        else if (role == CaptureRole.QuestA)
        {
            row["head_source"] = "QuestA_CenterEye";
            bool tracked = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye)
                .TryGetFeatureValue(CommonUsages.isTracked, out bool isTracked) && isTracked;
            if (operatorA != NetworkUserAvatar.Local || centerEye == null || !centerEyeBindingVerified
                || NetworkUserAvatar.LocalViewTransform != centerEye || !tracked)
                reasons.Add("CENTER_EYE_BINDING_OR_TRACKING_INVALID");
            else { h = centerEye.position; hq = centerEye.rotation; hasHead = true; }
        }
        else
        {
            row["head_source"] = "received_User1_HeadPosition";
            bool peerActive = false;
            foreach (PlayerRef peer in operatorA.Runner.ActivePlayers)
                if (peer == operatorA.Object.StateAuthority || peer == operatorA.Object.InputAuthority) peerActive = true;
            if (!peerActive || operatorA == NetworkUserAvatar.Local || !centerEyeBindingVerified)
                reasons.Add("REMOTE_USER1_BINDING_INVALID");
            else if (operatorA.TryGetSnapshotsBuffers(out _, out NetworkBehaviourBuffer ht, out _))
            {
                h = operatorA.GetPropertyReader<Vector3>(nameof(operatorA.HeadPosition)).Read(ht);
                hq = operatorA.GetPropertyReader<Quaternion>(nameof(operatorA.HeadRotation)).Read(ht);
                int tick = ht.Tick.Raw;
                row["head_snapshot_tick"] = tick.ToString(Invariant);
                if (tick != lastHeadTick) { lastHeadTick = tick; lastHeadBufferAdvance = now; }
                double age = (now - lastHeadBufferAdvance) * 1000;
                row["buffer_age_ms"] = F(age);
                if (age > localStaleSeconds * 1000) reasons.Add("STALE_HEAD_BUFFER");
                if (!row.TryGetValue("bottle_snapshot_tick", out string bottleTick)
                    || bottleTick != row["head_snapshot_tick"]) reasons.Add("SNAPSHOT_TICK_MISMATCH");
                hasHead = true;
            }
            else reasons.Add("HEAD_SNAPSHOT_UNAVAILABLE");
        }
#else
        reasons.Add("FUSION_UNAVAILABLE");
#endif
        if (hasHead) { Put(row, "head", h); PutRotation(row, "head", hq); }
        if (stamp > 0)
        {
            row["source_stamp_ns"] = stamp.ToString(Invariant);
            row["sample_id"] = row["source_stamp_ns"];
        }
        else reasons.Add("SOURCE_STAMP_UNAVAILABLE");
        if (role == CaptureRole.QuestA)
        {
            if (localDetection != null && localDetection.TryReadMeasurementPose(out Vector3 raw,
                out Vector3 local, out string frame, out long localStamp, out double received))
            {
                Put(row, "raw", raw); Put(row, "local_mr", local);
                row["source_frame"] = frame;
                row["local_source_stamp_ns"] = localStamp.ToString(Invariant);
                row["local_age_ms"] = F((now - received) * 1000);
                row["position_scale"] = F(localDetection.positionScale);
                Put(row, "display_offset", localDetection.MeasurementDisplayOffsetWorld);
                if (now - received > localStaleSeconds) reasons.Add("STALE_LOCAL_DETECTION");
                if (stamp != localStamp) reasons.Add("LOCAL_SOURCE_SAMPLE_MISMATCH");
            }
            else reasons.Add("LOCAL_DETECTION_UNAVAILABLE");
        }
        string token = stamp.ToString(Invariant) + ":" + lastHeadTick.ToString(Invariant)
            + ":" + (row.TryGetValue("network_pose_version", out string poseVersion) ? poseVersion : "");
        if (token != observedToken) { observedToken = token; observedTokenUtcNs = UtcNs(); }
        row["first_observed_utc_ns"] = observedTokenUtcNs.ToString(Invariant);
        row["valid"] = reasons.Count == 0 ? "true" : "false";
        row["invalid_reason"] = string.Join(";", reasons);
        row["capture_read_ms"] = F((System.Diagnostics.Stopwatch.GetTimestamp() - workStart)
            * 1000d / System.Diagnostics.Stopwatch.Frequency);
        StatusText = role + " " + (reasons.Count == 0 ? "CAPTURED / CALIBRATION_BLOCKED" : row["invalid_reason"]);
        if (hasHead && hasBottle)
        {
            Vector3 relative = ThreePointSpatialMath.RelativeToHead(p, h, hq);
            StatusText += "\nMR root relative to A Center Eye [m]\nXYZ " + relative.ToString("F3")
                + "  d=" + relative.magnitude.ToString("F3", Invariant);
        }
        if (measurementHud != null) measurementHud.text = StatusText;
        var cells = new string[Columns.Length];
        for (int i = 0; i < Columns.Length; i++) cells[i] = Csv(row.TryGetValue(Columns[i], out string value) ? value : "");
        writer.WriteLine(string.Join(",", cells));
    }

    private static void Put(Dictionary<string, string> row, string prefix, Vector3 p)
    { row[prefix + "_x"] = F(p.x); row[prefix + "_y"] = F(p.y); row[prefix + "_z"] = F(p.z); }
    private static void PutRotation(Dictionary<string, string> row, string prefix, Quaternion q)
    { row[prefix + "_qx"] = F(q.x); row[prefix + "_qy"] = F(q.y); row[prefix + "_qz"] = F(q.z); row[prefix + "_qw"] = F(q.w); }
    private static string F(double x) => x.ToString("R", Invariant);
    private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
    private static long UtcNs() => (DateTime.UtcNow.Ticks - 621355968000000000L) * 100L;
    private void StopWithError(string reason)
    { StatusText = "LOGGING_BLOCKED: " + reason; Debug.LogWarning("[ThreePointSpatialLogger] " + StatusText); Close(); enabled = false; }
    private void OnDisable() { Close(); }
    private void OnDestroy() { Close(); }
    private void Close() { try { writer?.Dispose(); } catch (Exception ex) { Debug.LogWarning(ex.Message); } writer = null; }
}
