using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

[Serializable] public sealed class BottleTelemetryCell { public string key, value; }
[Serializable] public sealed class BottleRelativeValue
{
    public string x_m="N/A", y_m="N/A", z_m="N/A", distance_m="N/A";
    public string status="N/A";
    public static BottleRelativeValue From(double[] p)
    {
        return new BottleRelativeValue { x_m=MeasurementCsv.Number(p[0]),y_m=MeasurementCsv.Number(p[1]),z_m=MeasurementCsv.Number(p[2]),
            distance_m=MeasurementCsv.Number(MeasurementPoseMath.Distance(p)),status="OBSERVED" };
    }
}
[Serializable] public sealed class PhotonBottleTelemetryPacket
{
    public int schema_version=1;
    public string data_kind, publisher_id, role, topic, packet_sequence, capture_index, capture_utc_ns, capture_monotonic_ns;
    public string capture_interval_ms="N/A", enqueue_interval_ms="N/A", enqueue_utc_ns, enqueue_monotonic_ns;
    public string run_id, session_id, source_id, source_session_id, object_id, measurement_point_id, network_object_id;
    public string network_pose_sequence="N/A", new_network_sequence_count, source_observation_age_ms="N/A", new_source_observation_count;
    public bool is_new_network_sequence, valid_data, pose_available, same_time_verified;
    public string tracking_status, hmd_time_status, source_age_note="Local elapsed time since source stamp last changed; not one-way network latency";
    public string skipped_transport_unready_total, transport_status="ENQUEUED_NOT_ACKNOWLEDGED", coordinate_axes="OperatorA_head_right_up_forward_m";
    public BottleRelativeValue network_relative=new BottleRelativeValue(), display_relative=new BottleRelativeValue();
    public BottleRelativeValue observed_network_relative=new BottleRelativeValue(), observed_display_relative=new BottleRelativeValue();
    public BottleTelemetryCell[] sample;
}

/// <summary>Pure encoder/sequence bookkeeping. No socket, runner or ROS API.</summary>
public sealed class PhotonBottleTelemetryEncoder
{
    public const string TopicA="/share_mr/measurement/operator_a/bottle_relative";
    public const string TopicB="/share_mr/measurement/operator_b/bottle_relative";
    private long sequence, lastCapture, lastEnqueue, newPoseCount, newObservationCount, observationAdvanced;
    private string identity;
    private readonly HashSet<string> seenPoses=new HashSet<string>();
    private readonly Dictionary<string,long> seenObservations=new Dictionary<string,long>();
    private readonly string publisher=Guid.NewGuid().ToString("N");
    public static string TopicFor(string role) => role=="QuestA"?TopicA:role=="QuestB"?TopicB:throw new ArgumentException("QuestA/QuestB required");
    private static string Get(IReadOnlyDictionary<string,string> row,string key,string fallback="") => row.TryGetValue(key,out string value)?value:fallback;
    private static double Number(IReadOnlyDictionary<string,string> row,string key)
    {
        if(!double.TryParse(Get(row,key),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)||!MeasurementPoseMath.Finite(value))throw new ArgumentException("Missing/nonfinite "+key);
        return value;
    }
    private static Vector3 Position(IReadOnlyDictionary<string,string> row,string p) => new Vector3((float)Number(row,p+"_x_m"),(float)Number(row,p+"_y_m"),(float)Number(row,p+"_z_m"));
    private static Quaternion Rotation(IReadOnlyDictionary<string,string> row,string p) => new Quaternion((float)Number(row,p+"_qx"),(float)Number(row,p+"_qy"),(float)Number(row,p+"_qz"),(float)Number(row,p+"_qw"));
    public PhotonBottleTelemetryPacket Encode(IReadOnlyDictionary<string,string> row,double[] pointOffset,long enqueueNs,long skipped)
    {
        string current=string.Join("\u001f",new[]{Get(row,"run_id"),Get(row,"session_id"),Get(row,"recording_id"),Get(row,"source_id"),Get(row,"source_session_id"),Get(row,"object_id"),Get(row,"role")});
        foreach(string key in new[]{"data_kind","run_id","session_id","source_id","source_session_id","object_id","measurement_point_id","network_object_id","role"})
            if(string.IsNullOrWhiteSpace(Get(row,key)))throw new ArgumentException("Missing experiment identity: "+key);
        if(identity!=null&&identity!=current)throw new ArgumentException("Identity changed: stop and restart publisher for a new recording");
        identity=current;
        long capture=long.Parse(Get(row,"monotonic_timestamp_ns"),CultureInfo.InvariantCulture);
        if(lastCapture!=0&&capture<=lastCapture)throw new ArgumentException("Capture monotonic clock did not advance");
        var packet=new PhotonBottleTelemetryPacket {data_kind=Get(row,"data_kind"),publisher_id=publisher,role=Get(row,"role"),topic=TopicFor(Get(row,"role")),packet_sequence=(++sequence).ToString(CultureInfo.InvariantCulture),
            capture_index=Get(row,"capture_index"),capture_utc_ns=Get(row,"capture_utc_ns"),capture_monotonic_ns=capture.ToString(CultureInfo.InvariantCulture),
            enqueue_monotonic_ns=enqueueNs.ToString(CultureInfo.InvariantCulture),enqueue_utc_ns=MeasurementCsv.UtcNs().ToString(CultureInfo.InvariantCulture),
            run_id=Get(row,"run_id"),session_id=Get(row,"session_id"),source_id=Get(row,"source_id"),source_session_id=Get(row,"source_session_id"),object_id=Get(row,"object_id"),
            measurement_point_id=Get(row,"measurement_point_id"),network_object_id=Get(row,"network_object_id"),network_pose_sequence=Get(row,"network_pose_version","N/A"),
            skipped_transport_unready_total=skipped.ToString(CultureInfo.InvariantCulture),
            tracking_status=Get(row,"role")=="QuestB"?"REMOTE_SOURCE_TRACKING_UNKNOWN":Get(row,"invalid_reason").Contains("HMD_TRACKING_UNAVAILABLE")?"UNTRACKED_OR_UNAVAILABLE":"TRACKED_AT_CAPTURE",
            hmd_time_status=Get(row,"role")=="QuestB"?"REMOTE_ACQUISITION_TIME_UNAVAILABLE":"LOCAL_POSE_OBSERVED_AT_CAPTURE_NOT_ACQUISITION_STAMP"};
        if(lastCapture!=0)packet.capture_interval_ms=MeasurementCsv.Number((capture-lastCapture)/1e6);
        if(lastEnqueue!=0)packet.enqueue_interval_ms=MeasurementCsv.Number((enqueueNs-lastEnqueue)/1e6);
        lastCapture=capture;lastEnqueue=enqueueNs;
        string pose=Get(row,"network_pose_version");
        if(!string.IsNullOrEmpty(pose)&&seenPoses.Add(pose)){packet.is_new_network_sequence=true;newPoseCount++;}
        packet.new_network_sequence_count=newPoseCount.ToString(CultureInfo.InvariantCulture);
        string stamp=Get(row,"source_stamp_ns");
        if(!string.IsNullOrEmpty(stamp)) {
            if(!seenObservations.TryGetValue(stamp,out observationAdvanced)){observationAdvanced=enqueueNs;seenObservations.Add(stamp,enqueueNs);newObservationCount++;}
            packet.source_observation_age_ms=MeasurementCsv.Number((enqueueNs-observationAdvanced)/1e6);
        }
        packet.new_source_observation_count=newObservationCount.ToString(CultureInfo.InvariantCulture);
        try {
            if(pointOffset==null)throw new ArgumentException("Measurement point unknown");
            Vector3 head=Position(row,"hmd");Quaternion rotation=Rotation(row,"hmd");
            packet.observed_network_relative=BottleRelativeValue.From(MeasurementPoseMath.Relative(Position(row,"bottle"),Rotation(row,"bottle"),pointOffset,head,rotation));
            packet.observed_display_relative=BottleRelativeValue.From(MeasurementPoseMath.Relative(Position(row,"display"),Rotation(row,"display"),pointOffset,head,rotation));
            packet.pose_available=true;
        } catch(ArgumentException) { packet.pose_available=false; }
        packet.valid_data=packet.pose_available&&Get(row,"observation_valid")=="true"&&Get(row,"is_stale")=="false"&&string.IsNullOrWhiteSpace(Get(row,"invalid_reason"));
        if(packet.valid_data){packet.network_relative=packet.observed_network_relative;packet.display_relative=packet.observed_display_relative;}
        // Existing Photon HeadPosition has no source acquisition stamp. Never claim simultaneous A/B measurements.
        packet.same_time_verified=false;
        var cells=new List<BottleTelemetryCell>();foreach(var pair in row)cells.Add(new BottleTelemetryCell {key=pair.Key,value=pair.Value});
        packet.sample=cells.ToArray();return packet;
    }
}
