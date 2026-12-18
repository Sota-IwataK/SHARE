using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.XR;

/// <summary>
/// Opt-in, local-only measurement logger. Attach only to a measurement scene copy.
/// It reads a tracked physical probe tip; it never changes a Transform or Photon state.
/// </summary>
public sealed class MRAccuracyProbeLogger : MonoBehaviour
{
    [SerializeField] private Transform observedProbeTip;
    [SerializeField] private string runId;
    [SerializeField] private string participantId;
    [SerializeField] private string calibrationSession;
    [SerializeField] private string[] pointIds = { "R0", "RX", "RZ", "E01", "E02", "E03" };
    [SerializeField, Min(1)] private int samplesPerPoint = 5;
    [SerializeField] private bool captureOnRightSecondaryButton;

    private StreamWriter writer;
    private string outputPath;
    private int captureCount;
    private bool previousButton;

    public string OutputPath => outputPath;

    private void Start()
    {
        if (observedProbeTip == null || string.IsNullOrWhiteSpace(runId)
            || string.IsNullOrWhiteSpace(participantId)
            || string.IsNullOrWhiteSpace(calibrationSession)
            || pointIds == null || pointIds.Length < 4 || samplesPerPoint < 1)
        {
            Debug.LogError("[MRAccuracyProbeLogger] Missing probe, identifiers, or point schedule. No file opened.");
            enabled = false;
            return;
        }

        for (int i = 0; i < pointIds.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(pointIds[i]))
            {
                Debug.LogError("[MRAccuracyProbeLogger] Empty point_id. No file opened.");
                enabled = false;
                return;
            }
        }

        string directory = Path.Combine(Application.persistentDataPath, "MRAccuracy");
        Directory.CreateDirectory(directory);
        string fileName = "observations_" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture)
            + "_" + Guid.NewGuid().ToString("N") + ".csv";
        outputPath = Path.Combine(directory, fileName);
        writer = new StreamWriter(new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
            new UTF8Encoding(false));
        writer.WriteLine("run_id,point_id,participant_id,timestamp_utc,coordinate_frame,observed_x,observed_y,observed_z,gt_x,gt_y,gt_z,calibration_session,sample_role,sample_index,capture_id,observation_source,probe_path,probe_local_x,probe_local_y,probe_local_z,parent_local_to_world,photon_room");
        writer.Flush();
        Debug.Log("[MRAccuracyProbeLogger] OPEN path=" + outputPath + " run_id=" + runId
            + " participant_id=" + participantId + " calibration_session=" + calibrationSession);
    }

    private void Update()
    {
        if (!captureOnRightSecondaryButton || writer == null) return;
        InputDevice device = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        bool pressed = device.isValid && device.TryGetFeatureValue(CommonUsages.secondaryButton, out bool value) && value;
        if (pressed && !previousButton) CaptureNextPoint();
        previousButton = pressed;
    }

    // Can also be connected to an isolated measurement-only UnityEvent button.
    public void CaptureNextPoint()
    {
        if (writer == null || observedProbeTip == null) return;
        int pointIndex = captureCount / samplesPerPoint;
        if (pointIndex >= pointIds.Length)
        {
            Debug.LogWarning("[MRAccuracyProbeLogger] Schedule complete; no further samples recorded.");
            return;
        }

        string pointId = pointIds[pointIndex];
        int sampleIndex = captureCount % samplesPerPoint + 1;
        string role = pointIndex < 3 ? "REF" : "EVAL";
        Vector3 world = observedProbeTip.position;
        Vector3 local = observedProbeTip.localPosition;
        Transform parent = observedProbeTip.parent;
        string matrix = parent != null ? FormatMatrix(parent.localToWorldMatrix) : "identity";
        PhotonFusionSharedRoomBootstrap bootstrap = FindFirstObjectByType<PhotonFusionSharedRoomBootstrap>();
        string room = bootstrap != null ? bootstrap.DebugRoomName : "unknown";
        string frame = "unity_world_" + participantId;
        string captureId = pointId + "_" + sampleIndex.ToString("D3", CultureInfo.InvariantCulture);
        string source = role == "REF" ? "physical_fiducial_touch" : "virtual_overlay_touch";

        string[] fields = {
            runId, pointId, participantId, DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), frame,
            F(world.x), F(world.y), F(world.z), "", "", "", calibrationSession, role,
            sampleIndex.ToString(CultureInfo.InvariantCulture), captureId, source, PathOf(observedProbeTip),
            F(local.x), F(local.y), F(local.z), matrix, room
        };
        writer.WriteLine(string.Join(",", Array.ConvertAll(fields, Csv)));
        writer.Flush();
        captureCount++;
        Debug.Log("[MRAccuracyProbeLogger] CAPTURE point_id=" + pointId + " sample_index=" + sampleIndex
            + " role=" + role + " world=" + world.ToString("F4") + " path=" + outputPath);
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

    private static string Csv(string value)
    {
        value = value ?? "";
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string PathOf(Transform value)
    {
        string path = value.name;
        while (value.parent != null)
        {
            value = value.parent;
            path = value.name + "/" + path;
        }
        return path;
    }

    private static string FormatMatrix(Matrix4x4 matrix)
    {
        StringBuilder builder = new StringBuilder();
        for (int row = 0; row < 4; row++)
        {
            for (int column = 0; column < 4; column++)
            {
                if (builder.Length > 0) builder.Append(';');
                builder.Append(F(matrix[row, column]));
            }
        }
        return builder.ToString();
    }
}
