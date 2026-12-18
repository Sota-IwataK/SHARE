using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

public static class MeasurementCsv
{
    public const string Columns = "schema_version,data_kind,run_id,session_id,recording_id,position_id,client_id,role,capture_index,event_type,capture_utc_ns,monotonic_timestamp_ns,source_stamp_ns,source_clock,sample_id,source_id,source_session_id,object_id,measurement_point_id,network_object_id,coordinate_frame,coordinate_frame_session,task_phase,task_phase_sequence,task_phase_tick,task_phase_source,task_phase_status,raw_frame_id,raw_x_m,raw_y_m,raw_z_m,raw_distance_m,confidence,detection_status,detection_count,depth_stamp_ns,depth_skew_ns,tf_target_frame,tf_x_m,tf_y_m,tf_z_m,tf_distance_m,tf_tx_m,tf_ty_m,tf_tz_m,tf_qx,tf_qy,tf_qz,tf_qw,tf_status,hmd_x_m,hmd_y_m,hmd_z_m,hmd_qx,hmd_qy,hmd_qz,hmd_qw,hmd_source,hmd_source_stamp_ns,local_hmd_x_m,local_hmd_y_m,local_hmd_z_m,local_hmd_qx,local_hmd_qy,local_hmd_qz,local_hmd_qw,bottle_x_m,bottle_y_m,bottle_z_m,bottle_qx,bottle_qy,bottle_qz,bottle_qw,display_x_m,display_y_m,display_z_m,display_qx,display_qy,display_qz,display_qw,relative_x_m,relative_y_m,relative_z_m,relative_distance_m,local_mr_x_m,local_mr_y_m,local_mr_z_m,position_scale,display_offset_x_m,display_offset_y_m,display_offset_z_m,local_detection_age_ms,head_snapshot_tick,bottle_snapshot_tick,snapshot_age_ms,network_pose_version,canonical_source_id,canonical_session_id,canonical_object_id,photon_status,has_state_authority,is_stale,observation_valid,invalid_reason,calibration_status";
    public static readonly string[] Fields = Columns.Split(',');
    public static readonly string[] FileNames = { "realsense.csv", "operator_a.csv", "operator_b.csv" };
    public static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    public static string Escape(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
    public static long UtcNs() => (DateTime.UtcNow.Ticks - 621355968000000000L) * 100L;
    public static long MonotonicNs()
    {
        long value = System.Diagnostics.Stopwatch.GetTimestamp();
        long frequency = System.Diagnostics.Stopwatch.Frequency;
        return value / frequency * 1000000000L + value % frequency * 1000000000L / frequency;
    }
    // Keep a 100 ms grid across 72/90 Hz rendering; skip expired slots without synthetic catch-up rows.
    public static long NextDeadlineNs(long now, long previous)
    {
        const long period = 100000000L;
        return previous <= 0 ? now + period : previous + ((now - previous) / period + 1) * period;
    }
}

[Serializable]
public sealed class MeasurementConfiguration
{
    public int schema_version = 2;
    public string run_id, session_id, position_id, client_id, source_id, source_session_id, object_id, measurement_point_id;
    public string data_kind = "measured";
    public string capture_mode = "SharedPhoton";
    public string capture_role = "QuestA";
    public string target_network_object_id;
    public bool center_eye_binding_confirmed;
    public bool object_binding_confirmed;
    public string expected_canonical_source_id, expected_canonical_session_id, expected_canonical_object_id;
    public double max_local_age_ms = 750;
    public string calibration_path;
    public void Validate()
    {
        if (schema_version != 2) throw new ArgumentException("Configuration schema_version must be 2.");
        foreach (string value in new[] { run_id, session_id, position_id, client_id, source_id, source_session_id, object_id, measurement_point_id })
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("All experiment identifiers are required.");
        if (data_kind != "measured" && data_kind != "synthetic_fixture" && data_kind != "verification_no_data")
            throw new ArgumentException("Unknown data_kind.");
        if (max_local_age_ms <= 0 || double.IsNaN(max_local_age_ms) || double.IsInfinity(max_local_age_ms))
            throw new ArgumentException("A finite positive max_local_age_ms is required.");
    }
}

[Serializable]
public sealed class MeasurementFileRecord
{
    public string file, status, sha256;
    public long rows;
}

[Serializable]
public sealed class MeasurementMetadata
{
    public int schema_version = 2;
    public string data_kind, run_id, session_id, recording_id, position_id, client_id, role;
    public long started_utc_ns, ended_utc_ns;
    public double target_hz = 10;
    public string recording_state, end_reason, calibration_sha256, unity_version, application_build_guid;
    public string build_provenance_json;
    public string measurement_configuration_json;
    public string capture_clock_note = "UTC is capture time, not source acquisition time. Monotonic ns is local to this process.";
    public string numeric_note = "CSV uses round-trip numeric strings; absent measurements are empty, never interpolated.";
    public string physical_calibration_status = "UNVERIFIED_UNLESS_SUPPLIED_CALIBRATION_EVIDENCE";
    public MeasurementFileRecord[] files;
    public List<string> events = new List<string>();
}

/// <summary>Local, exclusive session files and a streamed five-file ZIP. No networking.</summary>
public sealed class MeasurementArchive : IDisposable
{
    [Serializable] private sealed class CalibrationHeader { public int schema_version; }
    private readonly MeasurementConfiguration configuration;
    private readonly string role;
    private readonly int ownIndex;
    private readonly StreamWriter writer;
    private readonly HashSet<string> validFields = new HashSet<string>(MeasurementCsv.Fields);
    private bool closed;
    private long rows;
    public string DirectoryPath { get; }
    public string ZipPath { get; private set; }
    public MeasurementMetadata Metadata { get; }

    public MeasurementArchive(string root, string captureRole, MeasurementConfiguration config,
        string calibrationJson, string provenanceJson = "", byte[] originalCalibrationBytes = null)
    {
        config.Validate();
        ownIndex = Array.IndexOf(new[] { "RealSense", "QuestA", "QuestB" }, captureRole);
        if (ownIndex < 0) throw new ArgumentException("Unknown capture role.");
        if (string.IsNullOrWhiteSpace(calibrationJson) || calibrationJson.Trim()[0] != '{')
            throw new ArgumentException("A calibration JSON document is required, including explicit unknown fields.");
        CalibrationHeader calibrationHeader = JsonUtility.FromJson<CalibrationHeader>(calibrationJson);
        if (calibrationHeader == null || calibrationHeader.schema_version < 1) throw new ArgumentException("Calibration JSON schema_version required.");
        if (originalCalibrationBytes != null && Encoding.UTF8.GetString(originalCalibrationBytes).TrimStart('\uFEFF') != calibrationJson)
            throw new ArgumentException("Calibration bytes and parsed document differ.");
        configuration = JsonUtility.FromJson<MeasurementConfiguration>(JsonUtility.ToJson(config));
        role = captureRole;
        string id = Guid.NewGuid().ToString("N");
        DirectoryPath = Path.Combine(Path.GetFullPath(root), "recording_" + id);
        if (Directory.Exists(DirectoryPath)) throw new IOException("Session path already exists.");
        Directory.CreateDirectory(DirectoryPath);
        for (int i = 0; i < MeasurementCsv.FileNames.Length; i++)
        {
            string file = Path.Combine(DirectoryPath, MeasurementCsv.FileNames[i]);
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            using (var header = new StreamWriter(stream, new UTF8Encoding(false))) header.WriteLine(MeasurementCsv.Columns);
        }
        string calibrationPath = Path.Combine(DirectoryPath, "calibration.json");
        using (var stream = new FileStream(calibrationPath, FileMode.CreateNew, FileAccess.Write))
        {
            byte[] bytes = originalCalibrationBytes ?? new UTF8Encoding(false).GetBytes(calibrationJson);
            stream.Write(bytes, 0, bytes.Length);
        }
        writer = new StreamWriter(new FileStream(Path.Combine(DirectoryPath, MeasurementCsv.FileNames[ownIndex]),
            FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false), 65536);
        Metadata = new MeasurementMetadata {
            data_kind = config.data_kind, run_id = config.run_id, session_id = config.session_id,
            recording_id = id, position_id = config.position_id, client_id = config.client_id, role = captureRole,
            started_utc_ns = MeasurementCsv.UtcNs(), recording_state = "RECORDING",
            calibration_sha256 = HashFile(calibrationPath), unity_version = Application.unityVersion,
            application_build_guid = Application.buildGUID, build_provenance_json = provenanceJson,
            measurement_configuration_json = JsonUtility.ToJson(configuration, true),
            files = new MeasurementFileRecord[3]
        };
        for (int i = 0; i < 3; i++) Metadata.files[i] = new MeasurementFileRecord {
            file = MeasurementCsv.FileNames[i], status = i == ownIndex ? "RECORDING" : "NOT_COLLECTED_ON_THIS_CLIENT", rows = 0
        };
        try { WriteMetadata(); } catch { writer.Dispose(); throw; }
    }

    public void WriteSample(Dictionary<string, string> values)
    {
        if (closed) throw new InvalidOperationException("Session already ended.");
        foreach (string key in values.Keys)
            if (!validFields.Contains(key)) throw new ArgumentException("Unknown CSV column: " + key);
        var row = new Dictionary<string, string>(values) {
            ["schema_version"] = "2", ["data_kind"] = configuration.data_kind,
            ["run_id"] = configuration.run_id, ["session_id"] = configuration.session_id,
            ["recording_id"] = Metadata.recording_id, ["position_id"] = configuration.position_id,
            ["client_id"] = configuration.client_id, ["role"] = role,
            ["source_id"] = configuration.source_id, ["source_session_id"] = configuration.source_session_id,
            ["object_id"] = configuration.object_id, ["measurement_point_id"] = configuration.measurement_point_id
        };
        if (!row.ContainsKey("task_phase")) row["task_phase"] = "N/A";
        if (!row.ContainsKey("task_phase_status")) row["task_phase_status"] = "UNAVAILABLE";
        if (!row.ContainsKey("capture_utc_ns")) row["capture_utc_ns"] = MeasurementCsv.UtcNs().ToString(CultureInfo.InvariantCulture);
        if (!row.ContainsKey("monotonic_timestamp_ns")) row["monotonic_timestamp_ns"] = MeasurementCsv.MonotonicNs().ToString(CultureInfo.InvariantCulture);
        if (!row.ContainsKey("capture_index")) row["capture_index"] = (rows + 1).ToString(CultureInfo.InvariantCulture);
        if (!row.ContainsKey("event_type")) row["event_type"] = "sample";
        var cells = new string[MeasurementCsv.Fields.Length];
        for (int i = 0; i < cells.Length; i++) cells[i] = MeasurementCsv.Escape(row.TryGetValue(MeasurementCsv.Fields[i], out string value) ? value : "");
        writer.WriteLine(string.Join(",", cells));
        rows++;
    }

    public void AddEvent(string value) { if (!closed) Metadata.events.Add(MeasurementCsv.UtcNs() + ":" + value); }
    public void Flush() { if (!closed) writer.Flush(); }
    public void Finish(string reason = "explicit_stop")
    {
        if (closed) return;
        Exception ioError = null;
        try { writer.Flush(); } catch (Exception ex) { ioError = ex; }
        finally
        {
            try { writer.Dispose(); } catch (Exception ex) { ioError = ex; }
            closed = true;
        }
        Metadata.ended_utc_ns = MeasurementCsv.UtcNs();
        Metadata.recording_state = ioError != null ? "FINALIZED_IO_ERROR" : reason == "logging_error" ? "FINALIZED_LOGGING_ERROR" : "FINALIZED";
        if (ioError != null) Metadata.events.Add("CSV_IO_ERROR:" + ioError.Message);
        Metadata.end_reason = reason;
        Metadata.files[ownIndex].rows = rows;
        Metadata.files[ownIndex].status = ioError != null ? "IO_ERROR_ROWS_UNVERIFIED" : rows > 0 ? "RECORDED" : "NO_SAMPLES";
        foreach (MeasurementFileRecord file in Metadata.files) file.sha256 = HashFile(Path.Combine(DirectoryPath, file.file));
        WriteMetadata();
        ZipPath = Path.Combine(DirectoryPath, "experiment.zip");
        try
        {
            using (var output = new FileStream(ZipPath, FileMode.CreateNew, FileAccess.Write))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
            {
                foreach (string name in new[] { "realsense.csv", "operator_a.csv", "operator_b.csv", "calibration.json", "experiment_metadata.json" })
                {
                    ZipArchiveEntry entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.Fastest);
                    using (Stream destination = entry.Open())
                    using (var source = File.OpenRead(Path.Combine(DirectoryPath, name))) source.CopyTo(destination, 65536);
                }
            }
        }
        catch (Exception ex)
        {
            Metadata.recording_state = "FINALIZED_ZIP_FAILED";
            Metadata.events.Add("ZIP_FAILED:" + ex.Message);
            WriteMetadata();
            throw;
        }
    }

    private void WriteMetadata() => File.WriteAllText(Path.Combine(DirectoryPath, "experiment_metadata.json"),
        JsonUtility.ToJson(Metadata, true), new UTF8Encoding(false));
    public static string HashFile(string path)
    { using (var stream = File.OpenRead(path)) using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant(); }
    public void Dispose() { Finish("component_cleanup"); }
}
