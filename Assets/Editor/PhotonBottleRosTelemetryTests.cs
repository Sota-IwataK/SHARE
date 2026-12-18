#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public sealed class PhotonBottleRosTelemetryTests
{
    private sealed class FakeTransport : IMeasurementRosTransport {
        public bool ready=true;public bool Ready=>ready;public int registrations,sends;public string json,topic;
        public void Register(string t){registrations++;topic=t;}public void Enqueue(string t,string value){sends++;json=value;}
    }
    private static Dictionary<string,string> Row(string role="QuestA")
    {
        var row=new Dictionary<string,string>();foreach(string f in MeasurementCsv.Fields)row[f]="";
        foreach(string key in new[]{"run_id","session_id","recording_id","source_id","source_session_id","object_id","measurement_point_id","network_object_id"})row[key]="synthetic-"+key;
        row["schema_version"]="2";row["data_kind"]="synthetic_fixture";row["role"]=role;row["monotonic_timestamp_ns"]="1000000000";row["capture_utc_ns"]="1794400000123456789";
        row["capture_index"]="1";row["network_pose_version"]="7";row["source_stamp_ns"]=row["sample_id"]="1794400000123456789";
        row["observation_valid"]="true";row["is_stale"]="false";
        row["hmd_source"]=role=="QuestA"?"QuestA_CenterEye":"received_User1_HeadPosition";
        foreach(string prefix in new[]{"hmd","bottle","display","local_hmd"}){
            row[prefix+"_x_m"]="0";row[prefix+"_y_m"]="0";row[prefix+"_z_m"]="0";
            row[prefix+"_qx"]="0";row[prefix+"_qy"]="0";row[prefix+"_qz"]="0";row[prefix+"_qw"]="1";
        }
        row["bottle_z_m"]="2";row["display_z_m"]="2.25";return row;
    }
    [Test] public void DefaultOffNeverRegistersOrSends()
    {
        var go=new GameObject("default-off-telemetry");try{var logger=go.AddComponent<RealSpaceMeasurementLogger>();var publisher=go.AddComponent<PhotonBottleRosTelemetryPublisher>();
            publisher.measurement=logger;var transport=new FakeTransport();publisher.SetTransportForVerification(transport);publisher.StartPublishing();publisher.AcceptSampleForVerification(Row(),new double[3]);
            Assert.IsFalse(publisher.IsPublishing);Assert.AreEqual(0,transport.registrations);Assert.AreEqual(0,transport.sends);
        }finally{UnityEngine.Object.DestroyImmediate(go);}
    }
    [Test] public void ExistingTransportOnlyGetsReservedTopicAndStopPreventsNewEnqueues()
    {
        var go=new GameObject("transport-fixture");try{var publisher=go.AddComponent<PhotonBottleRosTelemetryPublisher>();publisher.measurement=go.AddComponent<RealSpaceMeasurementLogger>();
            var transport=new FakeTransport();publisher.SetTransportForVerification(transport);publisher.ArmAndStartPublishing();publisher.AcceptSampleForVerification(Row(),new double[3]);
            Assert.AreEqual(1,transport.registrations);Assert.AreEqual(1,transport.sends);Assert.AreEqual(PhotonBottleTelemetryEncoder.TopicA,transport.topic);
            publisher.StopPublishing();publisher.AcceptSampleForVerification(Row(),new double[3]);Assert.AreEqual(1,transport.sends);
            Assert.IsNull(go.GetComponent<Unity.Robotics.ROSTCPConnector.ROSConnection>());
        }finally{UnityEngine.Object.DestroyImmediate(go);}
    }
    [Test] public void UnreadyTransportSkipsWithoutRegistering()
    {
        var go=new GameObject("unready-fixture");try{var publisher=go.AddComponent<PhotonBottleRosTelemetryPublisher>();publisher.measurement=go.AddComponent<RealSpaceMeasurementLogger>();
            var transport=new FakeTransport{ready=false};publisher.SetTransportForVerification(transport);publisher.ArmAndStartPublishing();publisher.AcceptSampleForVerification(Row(),new double[3]);
            Assert.AreEqual(0,transport.sends);Assert.AreEqual(0,transport.registrations);StringAssert.Contains("N/A",publisher.StatusText);
        }finally{UnityEngine.Object.DestroyImmediate(go);}
    }
    [Test] public void NetworkAndDisplayedPosesRemainSeparate()
    {
        var p=new PhotonBottleTelemetryEncoder().Encode(Row(),new double[3],1000000000,0);
        Assert.AreEqual("2",p.network_relative.z_m);Assert.AreEqual("2.25",p.display_relative.z_m);Assert.IsFalse(p.same_time_verified);
        Assert.AreEqual("1794400000123456789",p.capture_utc_ns);
    }
    [Test] public void QuestBUsesReceivedAHeadRotationAndNeverOwnHead()
    {
        var row=Row("QuestB");row["hmd_x_m"]="10";row["bottle_x_m"]=row["display_x_m"]="11";row["bottle_z_m"]=row["display_z_m"]="0";
        Quaternion q=Quaternion.Euler(0,90,0);row["hmd_qy"]=MeasurementCsv.Number(q.y);row["hmd_qw"]=MeasurementCsv.Number(q.w);row["local_hmd_x_m"]="9999";
        row["observation_valid"]="false";row["invalid_reason"]="REMOTE_HMD_SOURCE_TIME_UNAVAILABLE";
        var p=new PhotonBottleTelemetryEncoder().Encode(row,new double[3],1000000000,0);
        Assert.AreEqual(1,double.Parse(p.observed_network_relative.z_m,CultureInfo.InvariantCulture),1e-5);
        Assert.AreEqual(0,double.Parse(p.observed_network_relative.x_m,CultureInfo.InvariantCulture),1e-5);
        Assert.AreEqual("N/A",p.network_relative.distance_m);Assert.AreEqual("REMOTE_SOURCE_TRACKING_UNKNOWN",p.tracking_status);Assert.IsFalse(p.same_time_verified);
    }
    [Test] public void RepeatedPoseSequenceDoesNotPretendNewUpdates()
    {
        var encoder=new PhotonBottleTelemetryEncoder();var row=Row();encoder.Encode(row,new double[3],1000000000,0);
        row["monotonic_timestamp_ns"]="1100000000";var p=encoder.Encode(row,new double[3],1100000000,0);
        Assert.AreEqual("100",p.capture_interval_ms);Assert.AreEqual("1",p.new_network_sequence_count);Assert.IsFalse(p.is_new_network_sequence);Assert.AreEqual("100",p.source_observation_age_ms);
        row["monotonic_timestamp_ns"]="1200000000";row["network_pose_version"]="8";row["source_stamp_ns"]="1794400000223456789";
        p=encoder.Encode(row,new double[3],1200000000,0);Assert.AreEqual("2",p.new_network_sequence_count);Assert.AreEqual("2",p.new_source_observation_count);
    }
    [Test] public void MissingPoseAndIdentityChangeCannotProduceValidData()
    {
        var encoder=new PhotonBottleTelemetryEncoder();var row=Row();row["bottle_x_m"]="NaN";
        var p=encoder.Encode(row,new double[3],1000000000,0);Assert.IsFalse(p.valid_data);Assert.AreEqual("N/A",p.network_relative.x_m);
        row["object_id"]="different";row["monotonic_timestamp_ns"]="1100000000";
        Assert.Throws<ArgumentException>(()=>encoder.Encode(row,new double[3],1100000000,0));
        Assert.Throws<ArgumentException>(()=>PhotonBottleTelemetryEncoder.TopicFor("Robot"));
    }
    [Serializable] public sealed class WireFixture {public string role,payload,receive_monotonic_ns,receive_utc_ns;}
    [Test] public void LoggerEmitsFrozenReadonlyIdentityAndConsumerFailureDoesNotStopCapture()
    {
        string root=Path.Combine(Path.GetTempPath(),"share-observer-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var cfg=new MeasurementConfiguration {data_kind="synthetic_fixture",run_id="fixture",session_id="fixture",client_id="fixture",position_id="fixture",source_id="fixture",source_session_id="fixture",object_id="fixture",measurement_point_id="fixture",capture_mode="LocalOperatorA",calibration_path="calibration.json"};
        File.WriteAllText(Path.Combine(root,"config.json"),JsonUtility.ToJson(cfg));File.WriteAllText(Path.Combine(root,"calibration.json"),"{\"schema_version\":2}");
        var go=new GameObject("observer-test");IReadOnlyDictionary<string,string> observed=null;
        try{
            var logger=go.AddComponent<RealSpaceMeasurementLogger>();logger.enableMeasurement=true;logger.configurationPath=Path.Combine(root,"config.json");
            logger.MeasurementSampleObserved+=row=>{throw new InvalidOperationException("Synthetic consumer failure");};
            logger.MeasurementSampleObserved+=row=>observed=row;
            logger.BeginRecording();Assert.IsTrue(logger.IsRecording);
            typeof(RealSpaceMeasurementLogger).GetMethod("Sample",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(logger,new object[]{MeasurementCsv.MonotonicNs()});
            Assert.IsTrue(logger.IsRecording);Assert.IsNotNull(observed);Assert.AreEqual("fixture",observed["run_id"]);Assert.AreEqual("QuestA",observed["role"]);Assert.AreEqual(105,observed.Count);
            Assert.Throws<NotSupportedException>(()=>((IDictionary<string,string>)observed)["object_id"]="mutated");
            logger.EndRecording();Assert.IsTrue(File.Exists(logger.LastZip));
        }finally{UnityEngine.Object.DestroyImmediate(go);}
    }
    [Test] public void ExportActualUnityJsonForPythonWireVerification()
    {
        string root=null;var args=Environment.GetCommandLineArgs();for(int i=0;i<args.Length-1;i++)if(args[i]=="-telemetryOutputRoot")root=args[i+1];
        if(root==null)root=Path.Combine(Path.GetTempPath(),"share-telemetry-fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using(var stream=new StreamWriter(Path.Combine(root,"unity_wire_fixture.jsonl"),false,new System.Text.UTF8Encoding(false)))
            foreach(string role in new[]{"QuestA","QuestB"}){
                var row=Row(role);if(role=="QuestB"){row["observation_valid"]="false";row["invalid_reason"]="REMOTE_HMD_SOURCE_TIME_UNAVAILABLE";}
                var packet=new PhotonBottleTelemetryEncoder().Encode(row,new double[3],1000000000,0);
                stream.WriteLine(JsonUtility.ToJson(new WireFixture{role=role,payload=JsonUtility.ToJson(packet),receive_monotonic_ns=role=="QuestA"?"2000000000":"2010000000",receive_utc_ns="1794400000123456789"}));
            }
        Assert.IsTrue(File.Exists(Path.Combine(root,"unity_wire_fixture.jsonl")));
    }
}
#endif
