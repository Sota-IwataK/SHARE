using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Geometry;

/// <summary>
/// Opt-in local trace for the fixed-physical-bottle experiment. This component only reads state.
/// Photon send/receive event names below mean first local observation of a version, not wire times.
/// </summary>
public sealed class MRDynamicTraceLogger : MonoBehaviour
{
    [SerializeField] private string runId;
    [SerializeField] private string participantId;
    [SerializeField] private string calibrationSession;
    [SerializeField, Min(1f)] private float sampleHz = 20f;
    [SerializeField] private int detectedTrackId;
    [SerializeField] private NetworkedSharedSceneObject targetBottle;
    [SerializeField] private YouBotPosSubscriber robotPoseSubscriber;
    [SerializeField] private DetectedBottlePoseSubscriber detectedBottleSubscriber;
    [SerializeField] private PhotonFusionSharedRoomBootstrap bootstrap;
    [SerializeField] private string robotPoseTopic = "/YouBot_Position";

    private StreamWriter writer;
    private double nextSampleTime;
    private int lastObservedVersion = -1;
    private string lastObservedNetworkId = "";
    private string outputPath;
    private bool recording;
    private bool traceEnded;
    private ROSConnection ros;
    private bool hasRosRobotPose;
    private Vector3 latestRosRobotRaw;
    private Vector3 latestRosRobotUnityAxes;
    private Quaternion latestRosRobotRotation;
    private string latestRosRobotFrame = "";
    private string latestRosRobotStamp = "";
    private string latestRosRobotReceiveUtc = "";
    private double latestRosRobotReceiveMonotonic;

    public string OutputPath => outputPath;

    private void Start()
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(participantId)
            || string.IsNullOrWhiteSpace(calibrationSession))
        {
            Debug.LogError("[MRDynamicTraceLogger] Missing run/participant/calibration ID. No file opened.");
            enabled = false;
            return;
        }

        string directory = Path.Combine(Application.persistentDataPath, "MRAccuracy");
        Directory.CreateDirectory(directory);
        outputPath = Path.Combine(directory, "dynamic_trace_"
            + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture)
            + "_" + Guid.NewGuid().ToString("N") + ".csv");
        writer = new StreamWriter(new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
            new UTF8Encoding(false));
        writer.WriteLine("run_id,participant_id,calibration_session,timestamp_utc,local_monotonic_s,event,photon_room,coordinate_frame,robot_pose_source,robot_pose_frame,robot_pose_header_stamp,robot_receive_utc,robot_receive_monotonic_s,robot_raw_x,robot_raw_y,robot_raw_z,robot_x,robot_y,robot_z,robot_qx,robot_qy,robot_qz,robot_qw,detection_source_frame,detection_local_monotonic_s,detection_x,detection_y,detection_z,bottle_network_id,bottle_origin,bottle_track_id,has_state_authority,network_pose_version,network_x,network_y,network_z,display_x,display_y,display_z,display_active,renderer_enabled_count,renderer_total_count");
        writer.Flush();
        Debug.Log("[MRDynamicTraceLogger] OPEN path=" + outputPath + " run_id=" + runId
            + " participant_id=" + participantId + " calibration_session=" + calibrationSession);
        if (!string.IsNullOrWhiteSpace(robotPoseTopic))
        {
            Ros2MessageRegistryCompatibility.EnsureRegistered();
            ros = ROSConnection.GetOrCreateInstance();
            // ROSConnection supports multiple callbacks on the same topic. Do not call Unsubscribe:
            // its implementation removes subscribers belonging to other components as well.
            ros.Subscribe<PoseStampedMsg>(robotPoseTopic, OnRobotPose);
        }
    }

    private void OnRobotPose(PoseStampedMsg message)
    {
        if (!recording || message == null || message.pose == null || message.pose.position == null) return;
        Vector3 raw = new Vector3((float)message.pose.position.x, (float)message.pose.position.y,
            (float)message.pose.position.z);
        latestRosRobotRaw = raw;
        latestRosRobotUnityAxes = new Vector3(-raw.x, raw.z, raw.y);
        latestRosRobotRotation = message.pose.orientation != null
            ? new Quaternion((float)message.pose.orientation.z, -(float)message.pose.orientation.x,
                (float)message.pose.orientation.y, -(float)message.pose.orientation.w)
            : Quaternion.identity;
        latestRosRobotFrame = message.header != null ? message.header.frame_id : "";
        latestRosRobotStamp = message.header != null && message.header.stamp != null
            && (message.header.stamp.sec != 0 || message.header.stamp.nanosec != 0)
            ? message.header.stamp.sec.ToString(CultureInfo.InvariantCulture) + "."
                + message.header.stamp.nanosec.ToString("D9", CultureInfo.InvariantCulture)
            : "";
        latestRosRobotReceiveUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        latestRosRobotReceiveMonotonic = Time.realtimeSinceStartupAsDouble;
        hasRosRobotPose = true;
    }

    // Wire these to measurement-only UI buttons. A stopped trace cannot be restarted in the same run.
    public void BeginTrace()
    {
        if (writer == null || recording || traceEnded) return;
        recording = true;
        nextSampleTime = 0;
        Debug.Log("[MRDynamicTraceLogger] BEGIN utc=" + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            + " path=" + outputPath);
    }

    public void EndTrace()
    {
        if (writer == null || !recording) return;
        recording = false;
        traceEnded = true;
        writer.Flush();
        Debug.Log("[MRDynamicTraceLogger] END utc=" + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            + " path=" + outputPath);
    }

    private void LateUpdate()
    {
        if (writer == null || !recording) return;
        double now = Time.realtimeSinceStartupAsDouble;
        if (now < nextSampleTime) return;
        nextSampleTime = now + 1.0 / Mathf.Max(1f, sampleHz);
        if (bootstrap == null) bootstrap = FindFirstObjectByType<PhotonFusionSharedRoomBootstrap>();
        if (robotPoseSubscriber == null) robotPoseSubscriber = FindFirstObjectByType<YouBotPosSubscriber>();
        if (detectedBottleSubscriber == null) detectedBottleSubscriber = FindFirstObjectByType<DetectedBottlePoseSubscriber>();
        ResolveBottle();

        string networkId = "";
        string origin = "";
        string track = "";
        string authority = "";
        string version = "";
        string nx = "", ny = "", nz = "";
        string dx = "", dy = "", dz = "";
        string active = "";
        string rendererEnabled = "", rendererTotal = "";
        string eventName = "SAMPLE";
#if FUSION_WEAVER && FUSION2
        if (targetBottle != null && targetBottle.Object != null && targetBottle.Object.Id.IsValid)
        {
            networkId = targetBottle.Object.Id.ToString();
            origin = targetBottle.SharedOrigin.ToString();
            track = targetBottle.SharedDetectedBottleTrackId.ToString(CultureInfo.InvariantCulture);
            authority = targetBottle.HasLocalStateAuthority ? "true" : "false";
            version = targetBottle.NetworkPoseVersion.ToString(CultureInfo.InvariantCulture);
            nx = F(targetBottle.NetworkPosition.x); ny = F(targetBottle.NetworkPosition.y); nz = F(targetBottle.NetworkPosition.z);
            dx = F(targetBottle.transform.position.x); dy = F(targetBottle.transform.position.y); dz = F(targetBottle.transform.position.z);
            active = targetBottle.gameObject.activeInHierarchy ? "true" : "false";
            Renderer[] renderers = targetBottle.GetComponentsInChildren<Renderer>(true);
            int enabledCount = 0;
            foreach (Renderer renderer in renderers)
                if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy) enabledCount++;
            rendererEnabled = enabledCount.ToString(CultureInfo.InvariantCulture);
            rendererTotal = renderers.Length.ToString(CultureInfo.InvariantCulture);
            if (networkId != lastObservedNetworkId || targetBottle.NetworkPoseVersion != lastObservedVersion)
            {
                eventName = targetBottle.HasLocalStateAuthority
                    ? "AUTHORITY_VERSION_FIRST_OBSERVED" : "REMOTE_VERSION_FIRST_OBSERVED";
                lastObservedNetworkId = networkId;
                lastObservedVersion = targetBottle.NetworkPoseVersion;
            }
        }
#endif
        Vector3 robot = Vector3.zero;
        Quaternion robotRotation = Quaternion.identity;
        bool hasPolledRobot = robotPoseSubscriber != null
            && Quaternion.Dot(robotPoseSubscriber.messageRotation, robotPoseSubscriber.messageRotation) > 0.5f;
        bool hasRobot = hasRosRobotPose || hasPolledRobot;
        if (hasRosRobotPose)
        {
            robot = latestRosRobotUnityAxes;
            robotRotation = latestRosRobotRotation;
        }
        else if (hasPolledRobot)
        {
            robot = robotPoseSubscriber.messagePosition;
            robotRotation = robotPoseSubscriber.messageRotation;
        }
        bool hasDetection = detectedBottleSubscriber != null && detectedBottleSubscriber.HasValidDetectedBottle;
        Vector3 detection = hasDetection ? detectedBottleSubscriber.LatestBottleUnityPosition : Vector3.zero;
        string[] fields = {
            runId, participantId, calibrationSession, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            now.ToString("R", CultureInfo.InvariantCulture), eventName,
            bootstrap != null ? bootstrap.DebugRoomName : "unknown", "unity_world_" + participantId,
            hasRosRobotPose ? "ROS_PoseStamped_tap" : (hasPolledRobot ? "YouBotPosSubscriber_poll" : "unavailable"),
            hasRosRobotPose ? latestRosRobotFrame : (hasPolledRobot ? "unity_robot_axes_unregistered" : ""),
            hasRosRobotPose ? latestRosRobotStamp : "",
            hasRosRobotPose ? latestRosRobotReceiveUtc : "",
            hasRosRobotPose ? latestRosRobotReceiveMonotonic.ToString("R", CultureInfo.InvariantCulture) : "",
            hasRosRobotPose ? F(latestRosRobotRaw.x) : "", hasRosRobotPose ? F(latestRosRobotRaw.y) : "",
            hasRosRobotPose ? F(latestRosRobotRaw.z) : "",
            hasRobot ? F(robot.x) : "", hasRobot ? F(robot.y) : "", hasRobot ? F(robot.z) : "",
            hasRobot ? F(robotRotation.x) : "", hasRobot ? F(robotRotation.y) : "",
            hasRobot ? F(robotRotation.z) : "", hasRobot ? F(robotRotation.w) : "",
            hasDetection ? detectedBottleSubscriber.LatestDetectionSourceFrame : "",
            hasDetection ? F(detectedBottleSubscriber.LatestDetectedBottleTimestamp) : "",
            hasDetection ? F(detection.x) : "", hasDetection ? F(detection.y) : "", hasDetection ? F(detection.z) : "",
            networkId, origin, track, authority, version, nx, ny, nz, dx, dy, dz, active,
            rendererEnabled, rendererTotal
        };
        writer.WriteLine(string.Join(",", Array.ConvertAll(fields, Csv)));
        writer.Flush();
    }

    private void ResolveBottle()
    {
        if (IsTargetBottle(targetBottle)) return;
        targetBottle = null;
        NetworkedSharedSceneObject[] candidates = FindObjectsByType<NetworkedSharedSceneObject>(FindObjectsSortMode.None);
        foreach (NetworkedSharedSceneObject candidate in candidates)
        {
            if (IsTargetBottle(candidate))
            {
                targetBottle = candidate;
                return;
            }
        }
    }

    private bool IsTargetBottle(NetworkedSharedSceneObject candidate)
    {
        if (candidate == null || !candidate.gameObject.activeInHierarchy
            || !candidate.IsPhotonSharedNetworkBottle)
            return false;
#if FUSION_WEAVER && FUSION2
        if (candidate.Object == null || !candidate.Object.Id.IsValid) return false;
#endif
        if (candidate.SharedOrigin != SharedBottleOrigin.RosDetected) return false;
#if FUSION_WEAVER && FUSION2
        return candidate.SharedDetectedBottleTrackId == detectedTrackId;
#else
        return true;
#endif
    }

    private void OnDisable() { Close(); }
    private void OnDestroy() { Close(); }
    private void Close()
    {
        if (writer == null) return;
        writer.Dispose();
        writer = null;
    }
    private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string Csv(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
}
