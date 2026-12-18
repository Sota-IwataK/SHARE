using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.XR;
#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

/// <summary>Explicit local measurement. Does not create a ROS connection, runner, or control request.</summary>
public sealed class RealSpaceMeasurementLogger : MonoBehaviour
{
    public enum OperatorRole { QuestA, QuestB }
    public bool enableMeasurement;
    public OperatorRole role;
    public MeasurementConfiguration configuration = new MeasurementConfiguration();
    public string configurationPath;
    public TextAsset calibrationDocument;
    public TextAsset buildProvenance;
    public Transform centerEye;
    public Transform trackingOrigin;
    public Transform localBottle;
    public TMP_Text statusHud;
    public DetectedBottlePoseSubscriber detection;
    [Serializable] private sealed class PointDefinition { public bool verified; public string id; public double[] mr_point_local_m; }
    [Serializable] private sealed class CalibrationDefinition { public int schema_version; public PointDefinition measurement_point; }
    private PointDefinition pointDefinition;

    private MeasurementArchive archive;
    private MeasurementConfiguration active;
    private OperatorRole captureRole;
    private NetworkedSharedSceneObject bottle;
    private NetworkUserAvatar user1;
    private PhotonFusionSharedRoomBootstrap bootstrap;
    private readonly List<XRInputSubsystem> originSystems = new List<XRInputSubsystem>();
    private long nextSampleNs, nextResolveNs, nextFlushNs, index, headAdvancedNs, sourceAdvancedNs, lastSourceStamp;
    private int lastHeadTick = int.MinValue;
    private string frameSession, previousPhoton, phaseAnnotation;
    private bool originChanged;
    private Vector3 previousOriginPosition, previousOriginScale;
    private Quaternion previousOriginRotation;
    public bool IsRecording => archive != null;
    public string StatusText { get; private set; } = "Measurement OFF";
    public string LastDirectory { get; private set; }
    public string LastZip { get; private set; }
    public event Action<IReadOnlyDictionary<string, string>> MeasurementSampleObserved;
    public double[] MeasurementPointOffsetMeters => pointDefinition?.mr_point_local_m == null ? null : (double[])pointDefinition.mr_point_local_m.Clone();

    // No Awake/Start auto-record path: these are measurement-only UI actions.
    public void ArmMeasurement() { enableMeasurement = true; SetStatus("Measurement ARMED; press Start to record."); }
    public void SetNetworkObjectId(string value) { if (!IsRecording) configuration.target_network_object_id = value?.Trim(); }
    public void SetPositionId(string value) { if (!IsRecording) configuration.position_id = value?.Trim(); }
    public void SetTaskPhaseAnnotation(string value) { phaseAnnotation = value; }

    [ContextMenu("Measurement/Begin Recording")]
    public void BeginRecording()
    {
        if (!enableMeasurement) { SetStatus("Measurement OFF: enable the measurement module first."); return; }
        if (IsRecording) return;
        try
        {
            string path = string.IsNullOrWhiteSpace(configurationPath)
                ? Path.Combine(Application.persistentDataPath, "RealSpaceMeasurement", "measurement_config.json") : configurationPath;
            if (!string.IsNullOrWhiteSpace(configurationPath) && !File.Exists(path)) throw new FileNotFoundException("Measurement configuration missing", path);
            active = File.Exists(path) ? JsonUtility.FromJson<MeasurementConfiguration>(File.ReadAllText(path))
                : JsonUtility.FromJson<MeasurementConfiguration>(JsonUtility.ToJson(configuration));
            active.Validate();
            if (active.capture_role == "QuestA") role = OperatorRole.QuestA;
            else if (active.capture_role == "QuestB") role = OperatorRole.QuestB;
            else throw new ArgumentException("capture_role must be QuestA or QuestB.");
            captureRole = role;
            if (active.capture_mode != "SharedPhoton" && active.capture_mode != "LocalOperatorA")
                throw new ArgumentException("capture_mode must be SharedPhoton or LocalOperatorA.");
            if (role == OperatorRole.QuestB && active.capture_mode != "SharedPhoton")
                throw new ArgumentException("QuestB requires received SharedPhoton state.");
            if (active.capture_mode == "SharedPhoton" && string.IsNullOrWhiteSpace(active.target_network_object_id))
                throw new ArgumentException("Select the exact target_network_object_id before recording.");
            string calPath = active.calibration_path;
            if (!string.IsNullOrWhiteSpace(calPath) && !Path.IsPathRooted(calPath)) calPath = Path.Combine(Path.GetDirectoryName(path), calPath);
            byte[] calibrationBytes = !string.IsNullOrWhiteSpace(calPath) ? File.ReadAllBytes(calPath)
                : calibrationDocument != null ? calibrationDocument.bytes : null;
            string calibration = calibrationBytes != null ? System.Text.Encoding.UTF8.GetString(calibrationBytes).TrimStart('\uFEFF') : null;
            if (string.IsNullOrWhiteSpace(calibration)) throw new ArgumentException("Supply calibration.json, with unknowns explicit if uncalibrated.");
            pointDefinition = JsonUtility.FromJson<CalibrationDefinition>(calibration)?.measurement_point;
            archive = new MeasurementArchive(Path.Combine(Application.persistentDataPath, "RealSpaceMeasurement"),
                role.ToString(), active, calibration, buildProvenance != null ? buildProvenance.text : "", calibrationBytes);
            LastDirectory = archive.DirectoryPath;
            LastZip = null;
            frameSession = Guid.NewGuid().ToString("N");
            originChanged = false;
            index = nextSampleNs = nextResolveNs = nextFlushNs = 0;
            lastHeadTick = int.MinValue;
            lastSourceStamp = 0;
            previousPhoton = null;
            SubsystemManager.GetSubsystems(originSystems);
            foreach (XRInputSubsystem system in originSystems) system.trackingOriginUpdated += OnOriginUpdated;
            if (trackingOrigin != null) RememberOrigin();
            archive.AddEvent("EXPLICIT_START");
            SetStatus("RECORDING 10 Hz target\n" + LastDirectory);
            Debug.Log("[RealSpaceMeasurement] START role=" + role + " directory=" + LastDirectory);
        }
        catch (Exception ex) { Fail(ex); }
    }

    [ContextMenu("Measurement/End Recording and ZIP")]
    public void EndRecording() { End("explicit_stop"); }
    private void End(string reason)
    {
        foreach (XRInputSubsystem system in originSystems) system.trackingOriginUpdated -= OnOriginUpdated;
        originSystems.Clear();
        MeasurementArchive ending = archive;
        archive = null;
        if (ending == null) return;
        try
        {
            ending.Finish(reason);
            LastZip = ending.ZipPath;
            SetStatus("SAVED / ZIP\n" + LastZip);
            Debug.Log("[RealSpaceMeasurement] STOP reason=" + reason + " zip=" + LastZip);
        }
        catch (Exception ex)
        { SetStatus("LOGGING ERROR; CSV retained at " + LastDirectory + "\n" + ex.Message); Debug.LogWarning(StatusText); }
    }

    private void LateUpdate()
    {
        if (!IsRecording) return;
        if (!enableMeasurement) { End("measurement_disabled"); return; }
        long now = MeasurementCsv.MonotonicNs();
        if (now < nextSampleNs) return;
        try
        {
            if (nextSampleNs > 0 && now - nextSampleNs >= 100000000L)
                archive.AddEvent("SAMPLE_DEADLINES_MISSED:" + ((now - nextSampleNs) / 100000000L));
            nextSampleNs = MeasurementCsv.NextDeadlineNs(now, nextSampleNs);
            if (now >= nextResolveNs) { nextResolveNs = now + 1000000000L; ResolveReferences(); }
            if (trackingOrigin != null && (trackingOrigin.position != previousOriginPosition
                || trackingOrigin.rotation != previousOriginRotation || trackingOrigin.lossyScale != previousOriginScale))
            { OnOriginUpdated(null); RememberOrigin(); }
            Sample(now);
            if (archive != null && now >= nextFlushNs) { nextFlushNs = now + 1000000000L; archive.Flush(); }
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void ResolveReferences()
    {
        if (detection == null) detection = FindFirstObjectByType<DetectedBottlePoseSubscriber>();
        if (bootstrap == null) bootstrap = FindFirstObjectByType<PhotonFusionSharedRoomBootstrap>();
#if FUSION_WEAVER && FUSION2
        bottle = null;
        foreach (NetworkedSharedSceneObject item in FindObjectsByType<NetworkedSharedSceneObject>(FindObjectsSortMode.None))
            if (item.Object != null && item.Object.Id.ToString() == active.target_network_object_id)
            { if (bottle != null) { bottle = null; break; } bottle = item; }
        user1 = null;
        foreach (NetworkUserAvatar item in FindObjectsByType<NetworkUserAvatar>(FindObjectsSortMode.None))
            if (item.IsNetworkStateReady && item.Object != null && item.ParticipantId == SharedMRParticipantId.User1)
            { if (user1 != null) { user1 = null; break; } user1 = item; }
#endif
    }

    private void Sample(long now)
    {
        var row = new Dictionary<string, string> {
            {"capture_index", (++index).ToString()}, {"event_type", "sample"},
            {"capture_utc_ns", MeasurementCsv.UtcNs().ToString()}, {"monotonic_timestamp_ns", now.ToString()},
            {"coordinate_frame", captureRole == OperatorRole.QuestA ? "UnityWorldA" : "Photon_numeric_world_on_QuestB"},
            {"coordinate_frame_session", frameSession}, {"tf_status", "NOT_APPLIED_TO_UNITY_POSES"},
            {"calibration_status", originChanged ? "ORIGIN_CHANGED_RECALIBRATION_REQUIRED" : "SEE_FROZEN_CALIBRATION_JSON"}
        };
        var flags = new List<string>();
        if (!active.object_binding_confirmed) flags.Add("OBJECT_BINDING_UNCONFIRMED");
        bool stale = false, hasHead = false, hasBottle = false;
        Vector3 head = default, point = default;
        Quaternion headRotation = Quaternion.identity, bottleRotation = Quaternion.identity;
        long sourceStamp = 0;
        if (centerEye != null)
        { Put(row, "local_hmd", centerEye.position); PutRotation(row, "local_hmd", centerEye.rotation); }
        if (captureRole == OperatorRole.QuestA)
        {
            row["hmd_source"] = "QuestA_CenterEye";
            if (centerEye == null) flags.Add("CENTER_EYE_MISSING");
            else { head = centerEye.position; headRotation = centerEye.rotation; hasHead = true; }
            if (!active.center_eye_binding_confirmed) flags.Add("CENTER_EYE_BINDING_UNCONFIRMED");
            bool tracked = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye).TryGetFeatureValue(CommonUsages.isTracked, out bool yes) && yes;
            if (!tracked) flags.Add("HMD_TRACKING_UNAVAILABLE");
            if (detection != null && detection.TryReadMeasurementPose(out _, out Vector3 local,
                out string frame, out long stamp, out double receivedSeconds))
            {
                Put(row, "local_mr", local);
                row["raw_frame_id"] = frame;
                double age = (Time.realtimeSinceStartupAsDouble - receivedSeconds) * 1000d;
                row["local_detection_age_ms"] = N(age);
                row["position_scale"] = N(detection.positionScale);
                Put(row, "display_offset", detection.MeasurementDisplayOffsetWorld);
                row["detection_status"] = age <= active.max_local_age_ms ? "OBSERVED" : "STALE";
                if (age > active.max_local_age_ms) { stale = true; flags.Add("STALE_LOCAL_DETECTION"); }
                if (active.capture_mode == "LocalOperatorA") sourceStamp = stamp;
                else row["source_stamp_ns"] = stamp.ToString(); // Compared with network source below.
            }
            else { row["detection_status"] = "NO_OBSERVATION"; flags.Add("LOCAL_DETECTION_MISSING"); }
        }
        string photon = active.capture_mode == "LocalOperatorA" ? "NOT_USED_LOCAL_MODE"
            : bootstrap != null && bootstrap.IsRunning ? "CONNECTED" : "DISCONNECTED";
        row["photon_status"] = photon;
        if (photon != previousPhoton) { archive.AddEvent("PHOTON_STATUS:" + photon); previousPhoton = photon; }
        if (active.capture_mode == "LocalOperatorA")
        {
            if (localBottle != null)
            { point = localBottle.position; bottleRotation = localBottle.rotation; hasBottle = true; Put(row, "display", point); PutRotation(row, "display", bottleRotation); }
            else flags.Add("LOCAL_BOTTLE_REFERENCE_MISSING");
            ReadPhase(row, false, flags);
        }
        else
        {
            if (photon != "CONNECTED") flags.Add("PHOTON_DISCONNECTED");
#if FUSION_WEAVER && FUSION2
            if (bottle == null || bottle.Object == null || bottle.Runner == null || !bottle.Runner.IsRunning)
                flags.Add("BOTTLE_NETWORK_OBJECT_UNAVAILABLE");
            else
            {
                row["network_object_id"] = bottle.Object.Id.ToString();
                row["has_state_authority"] = bottle.HasLocalStateAuthority ? "true" : "false";
                point = bottle.NetworkPosition; bottleRotation = bottle.NetworkRotation;
                sourceStamp = bottle.SharedSourceTimestampType == SharedTimestampSource.RosHeader ? bottle.SharedSourceTimestamp : 0;
                row["network_pose_version"] = bottle.NetworkPoseVersion.ToString();
                bool canonical = bottle.HasCanonicalBottleIdentity;
                string canonicalSource = bottle.CanonicalSourceIdValue.ToString(), canonicalSession = bottle.CanonicalSessionIdValue.ToString();
                string canonicalObject = bottle.CanonicalObjectIdValue.ToString(), canonicalFrame = bottle.CanonicalFrameIdValue.ToString();
                string canonicalClock = bottle.CanonicalObservationClockDomainValue.ToString();
                long canonicalStamp = (long)bottle.CanonicalObservationStampSecValue * 1000000000L + bottle.CanonicalObservationStampNanosecValue;
                int origin = (int)bottle.SharedOrigin, visual = (int)bottle.DetectionVisualState;
                if (captureRole == OperatorRole.QuestB)
                {
                    if (bottle.HasLocalStateAuthority) flags.Add("QUEST_B_IS_AUTHORITY_NOT_RECEIVER");
                    if (bottle.TryGetSnapshotsBuffers(out _, out NetworkBehaviourBuffer bt, out _))
                    {
                        point = bottle.GetPropertyReader<Vector3>(nameof(bottle.NetworkPosition)).Read(bt);
                        bottleRotation = bottle.GetPropertyReader<Quaternion>(nameof(bottle.NetworkRotation)).Read(bt);
                        row["bottle_snapshot_tick"] = bt.Tick.Raw.ToString();
                        int kind = bottle.GetPropertyReader<int>(nameof(bottle.TelemetryTimestampTypeValue)).Read(bt);
                        sourceStamp = kind == (int)SharedTimestampSource.RosHeader
                            ? bottle.GetPropertyReader<long>(nameof(bottle.TelemetrySourceTimestampValue)).Read(bt) : 0;
                        canonical = bottle.GetPropertyReader<NetworkBool>(nameof(bottle.CanonicalIdentityValid)).Read(bt);
                        canonicalSource = bottle.GetPropertyReader<NetworkString<_64>>(nameof(bottle.CanonicalSourceIdValue)).Read(bt).ToString();
                        canonicalSession = bottle.GetPropertyReader<NetworkString<_128>>(nameof(bottle.CanonicalSessionIdValue)).Read(bt).ToString();
                        canonicalObject = bottle.GetPropertyReader<ulong>(nameof(bottle.CanonicalObjectIdValue)).Read(bt).ToString();
                        canonicalFrame = bottle.GetPropertyReader<NetworkString<_128>>(nameof(bottle.CanonicalFrameIdValue)).Read(bt).ToString();
                        canonicalClock = bottle.GetPropertyReader<NetworkString<_64>>(nameof(bottle.CanonicalObservationClockDomainValue)).Read(bt).ToString();
                        canonicalStamp = (long)bottle.GetPropertyReader<int>(nameof(bottle.CanonicalObservationStampSecValue)).Read(bt) * 1000000000L
                            + bottle.GetPropertyReader<uint>(nameof(bottle.CanonicalObservationStampNanosecValue)).Read(bt);
                        row["network_pose_version"] = bottle.GetPropertyReader<int>(nameof(bottle.NetworkPoseVersion)).Read(bt).ToString();
                        origin = bottle.GetPropertyReader<int>(nameof(bottle.NetworkBottleOrigin)).Read(bt);
                        visual = bottle.GetPropertyReader<int>(nameof(bottle.NetworkDetectionVisualState)).Read(bt);
                    }
                    else flags.Add("BOTTLE_SNAPSHOT_UNAVAILABLE");
                }
                if (canonical)
                {
                    row["canonical_source_id"] = canonicalSource;
                    row["canonical_session_id"] = canonicalSession;
                    row["canonical_object_id"] = canonicalObject;
                    if (!string.IsNullOrWhiteSpace(active.expected_canonical_source_id)
                        && row["canonical_source_id"] != active.expected_canonical_source_id) flags.Add("CANONICAL_SOURCE_ID_MISMATCH");
                    if (!string.IsNullOrWhiteSpace(active.expected_canonical_session_id)
                        && row["canonical_session_id"] != active.expected_canonical_session_id) flags.Add("CANONICAL_SOURCE_SESSION_MISMATCH");
                    if (!string.IsNullOrWhiteSpace(active.expected_canonical_object_id)
                        && row["canonical_object_id"] != active.expected_canonical_object_id) flags.Add("CANONICAL_OBJECT_ID_MISMATCH");
                    row["raw_frame_id"] = canonicalFrame;
                    if (sourceStamp == 0 && (canonicalClock == "ROS_HEADER" || canonicalClock == "ros_header")) sourceStamp = canonicalStamp;
                }
                if (origin == (int)SharedBottleOrigin.Manual) flags.Add("BOTTLE_IS_NOT_ROS_DERIVED");
                if (visual == (int)PhotonSharedBottleDetectionVisualState.Lost
                    || visual == (int)PhotonSharedBottleDetectionVisualState.Stale)
                { stale = true; flags.Add("BOTTLE_DETECTION_STALE_OR_LOST"); }
                Put(row, "display", bottle.transform.position); PutRotation(row, "display", bottle.transform.rotation);
                hasBottle = true;
            }
            if (captureRole == OperatorRole.QuestA)
            {
                if (user1 != NetworkUserAvatar.Local || user1 == null) flags.Add("OPERATOR_A_USER1_BINDING_INVALID");
                if (centerEye != NetworkUserAvatar.LocalViewTransform) flags.Add("CENTER_EYE_DIFFERS_FROM_AVATAR_SOURCE");
            }
            else
            {
                row["hmd_source"] = "received_User1_HeadPosition";
                if (user1 == null || user1.Object == null || user1 == NetworkUserAvatar.Local
                    || user1.Runner == null || !user1.Runner.IsRunning) flags.Add("REMOTE_USER1_UNAVAILABLE");
                else if (user1.TryGetSnapshotsBuffers(out _, out NetworkBehaviourBuffer ht, out _))
                {
                    head = user1.GetPropertyReader<Vector3>(nameof(user1.HeadPosition)).Read(ht);
                    headRotation = user1.GetPropertyReader<Quaternion>(nameof(user1.HeadRotation)).Read(ht);
                    hasHead = true;
                    int tick = ht.Tick.Raw;
                    row["head_snapshot_tick"] = tick.ToString();
                    if (tick != lastHeadTick) { lastHeadTick = tick; headAdvancedNs = now; }
                    double age = (now - headAdvancedNs) / 1e6;
                    row["snapshot_age_ms"] = N(age);
                    if (age > active.max_local_age_ms) { stale = true; flags.Add("REMOTE_SNAPSHOT_STALE"); }
                    if (!row.TryGetValue("bottle_snapshot_tick", out string btick) || btick != tick.ToString()) flags.Add("HEAD_BOTTLE_SNAPSHOT_TICK_MISMATCH");
                    // No acquisition stamp exists on HeadPosition. Leave hmd_source_stamp_ns empty.
                    flags.Add("REMOTE_HMD_SOURCE_TIME_UNAVAILABLE");
                }
                else flags.Add("REMOTE_HEAD_SNAPSHOT_UNAVAILABLE");
            }
#else
            flags.Add("FUSION_UNAVAILABLE");
#endif
            ReadPhase(row, true, flags);
        }
        if (hasHead) { Put(row, "hmd", head); PutRotation(row, "hmd", headRotation); }
        if (hasBottle) { Put(row, "bottle", point); PutRotation(row, "bottle", bottleRotation); }
        if (sourceStamp > 0)
        {
            if (lastSourceStamp != sourceStamp) { lastSourceStamp = sourceStamp; sourceAdvancedNs = now; }
            if (now - sourceAdvancedNs > active.max_local_age_ms * 1000000d)
            { stale = true; flags.Add("SOURCE_SAMPLE_NOT_ADVANCING"); }
            if (row.TryGetValue("source_stamp_ns", out string localStamp) && localStamp != sourceStamp.ToString()) flags.Add("LOCAL_NETWORK_SOURCE_SAMPLE_MISMATCH");
            row["source_stamp_ns"] = row["sample_id"] = sourceStamp.ToString();
            row["source_clock"] = "ROS_HEADER";
        }
        else { row.Remove("source_stamp_ns"); flags.Add("SOURCE_SAMPLE_TIME_UNAVAILABLE"); }
        if (originChanged) flags.Add("TRACKING_ORIGIN_CHANGED");
        if (pointDefinition == null || !pointDefinition.verified || pointDefinition.id != active.measurement_point_id)
            flags.Add("MR_POINT_CORRESPONDENCE_UNVERIFIED");
        if (hasHead && hasBottle && pointDefinition?.mr_point_local_m != null)
        {
            try
            {
                double[] relative = MeasurementPoseMath.Relative(point, bottleRotation, pointDefinition?.mr_point_local_m, head, headRotation);
                row["relative_x_m"] = N(relative[0]); row["relative_y_m"] = N(relative[1]); row["relative_z_m"] = N(relative[2]);
                row["relative_distance_m"] = N(MeasurementPoseMath.Distance(relative));
            }
            catch (ArgumentException) { flags.Add("NONFINITE_OR_INVALID_POSE"); }
        }
        row["is_stale"] = stale ? "true" : "false";
        row["observation_valid"] = flags.Count == 0 ? "true" : "false";
        row["invalid_reason"] = string.Join(";", flags);
        archive.WriteSample(row);
        // A measurement consumer must never interrupt capture/control, or mutate the stored row.
        if (MeasurementSampleObserved != null)
        {
            var emitted = new Dictionary<string, string>();
            foreach (string field in MeasurementCsv.Fields) emitted[field] = row.TryGetValue(field, out string cell) ? cell : "";
            emitted["schema_version"]="2"; emitted["data_kind"]=active.data_kind; emitted["run_id"]=active.run_id; emitted["session_id"]=active.session_id;
            emitted["recording_id"]=archive.Metadata.recording_id; emitted["position_id"]=active.position_id; emitted["client_id"]=active.client_id; emitted["role"]=captureRole.ToString();
            emitted["source_id"]=active.source_id; emitted["source_session_id"]=active.source_session_id; emitted["object_id"]=active.object_id; emitted["measurement_point_id"]=active.measurement_point_id;
            var snapshot = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(emitted);
            foreach (Action<IReadOnlyDictionary<string, string>> consumer in MeasurementSampleObserved.GetInvocationList())
                try { consumer(snapshot); } catch (Exception error) { Debug.LogWarning("[MeasurementConsumer] " + error.Message); }
        }
        SetStatus("RECORDING " + captureRole + " rows=" + index + " " + photon + "\n"
            + (row.TryGetValue("relative_distance_m", out string d) ? "A-head distance [m] " + d : "Pose unavailable")
            + "\n" + row["invalid_reason"]);
    }

    private void ReadPhase(Dictionary<string, string> row, bool shared, List<string> flags)
    {
        row["task_phase"] = "N/A"; row["task_phase_status"] = "UNAVAILABLE";
#if FUSION_WEAVER && FUSION2
        SharedTeamControlStateNetwork control = SharedTeamControlStateNetwork.Instance;
        if (shared && control != null && control.Object != null && control.Runner != null && control.Runner.IsRunning)
        {
            int phase = control.TaskPhaseValue;
            int sequence = control.SequenceValue;
            if (captureRole == OperatorRole.QuestB && control.TryGetSnapshotsBuffers(out _, out NetworkBehaviourBuffer ct, out _))
            {
                phase = control.GetPropertyReader<int>(nameof(control.TaskPhaseValue)).Read(ct);
                sequence = control.GetPropertyReader<int>(nameof(control.SequenceValue)).Read(ct);
                row["task_phase_tick"] = ct.Tick.Raw.ToString();
                if (row.TryGetValue("head_snapshot_tick", out string tick) && tick != ct.Tick.Raw.ToString())
                    flags.Add("TASK_PHASE_SNAPSHOT_TICK_MISMATCH");
            }
            else
            {
                row["task_phase_tick"] = control.Runner.Tick.Raw.ToString();
                if (captureRole == OperatorRole.QuestB) flags.Add("TASK_PHASE_SNAPSHOT_UNAVAILABLE");
            }
            if (CoordinationStateMachine.TryParsePhase(phase, out TaskPhase parsed))
            {
                row["task_phase"] = parsed.ToString(); row["task_phase_sequence"] = sequence.ToString();
                row["task_phase_source"] = "SharedTeamControlStateNetwork";
                row["task_phase_status"] = captureRole == OperatorRole.QuestB && flags.Contains("TASK_PHASE_SNAPSHOT_UNAVAILABLE") ? "TIMING_UNVERIFIED" : "OBSERVED";
                return;
            }
        }
#endif
        if (!string.IsNullOrWhiteSpace(phaseAnnotation))
        { row["task_phase"] = phaseAnnotation; row["task_phase_source"] = "operator_annotation"; row["task_phase_status"] = "ANNOTATED"; }
    }

    private void OnOriginUpdated(XRInputSubsystem ignored)
    { frameSession = Guid.NewGuid().ToString("N"); originChanged = true; archive?.AddEvent("TRACKING_ORIGIN_CHANGED:" + frameSession); }
    private void RememberOrigin()
    { previousOriginPosition = trackingOrigin.position; previousOriginRotation = trackingOrigin.rotation; previousOriginScale = trackingOrigin.lossyScale; }
    private void SetStatus(string value) { StatusText = value; if (statusHud != null) statusHud.text = value; }
    private void Fail(Exception error) { archive?.AddEvent("LOGGING_ERROR:" + error.Message); End("logging_error"); SetStatus("LOGGING ERROR: " + error.Message); Debug.LogWarning("[RealSpaceMeasurement] " + error); }
    private void OnApplicationPause(bool paused) { if (paused && archive != null) { try { archive.AddEvent("APPLICATION_PAUSED"); archive.Flush(); } catch (Exception ex) { Fail(ex); } } }
    private void OnApplicationQuit() { End("application_quit"); }
    private void OnDisable() { End("component_disabled"); }
    private static string N(double value) => MeasurementCsv.Number(value);
    private static void Put(Dictionary<string, string> row, string p, Vector3 v)
    { row[p + "_x_m"] = N(v.x); row[p + "_y_m"] = N(v.y); row[p + "_z_m"] = N(v.z); }
    private static void PutRotation(Dictionary<string, string> row, string p, Quaternion q)
    { row[p + "_qx"] = N(q.x); row[p + "_qy"] = N(q.y); row[p + "_qz"] = N(q.z); row[p + "_qw"] = N(q.w); }
}
