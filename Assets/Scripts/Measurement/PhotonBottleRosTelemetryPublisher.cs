using System;
using System.Collections.Generic;
using RosMessageTypes.Std;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector;

public interface IMeasurementRosTransport
{
    bool Ready { get; }
    void Register(string topic);
    void Enqueue(string topic,string json);
}

/// <summary>Explicit OFF-by-default forwarding on an already existing connection. Never creates/connects ROS or Photon.</summary>
public sealed class PhotonBottleRosTelemetryPublisher : MonoBehaviour
{
    public bool enablePublishing;
    public RealSpaceMeasurementLogger measurement;
    public ROSConnection existingConnection;
    private IMeasurementRosTransport transport;
    private PhotonBottleTelemetryEncoder encoder;
    private string registeredTopic;
    private long skipped;
    public bool IsPublishing { get; private set; }
    public string StatusText { get; private set; }="ROS measurement OFF";
    public long EnqueuedCount { get; private set; }
    public void SetTransportForVerification(IMeasurementRosTransport value) { if(IsPublishing)throw new InvalidOperationException("Stop first");transport=value;registeredTopic=null; }
    public void ArmAndStartPublishing(){enablePublishing=true;StartPublishing();}
    public void StartPublishing()
    {
        if(!enablePublishing){StatusText="ROS measurement OFF";return;}
        if(IsPublishing)return;
        if(measurement==null){StatusText="N/A: bind RealSpaceMeasurementLogger";return;}
        encoder=new PhotonBottleTelemetryEncoder();skipped=EnqueuedCount=0;
        measurement.MeasurementSampleObserved+=OnSample;IsPublishing=true;
        StatusText="ARMED: awaiting SharedPhoton recording and existing ROS connection";
    }
    public void StopPublishing()
    {
        if(measurement!=null)measurement.MeasurementSampleObserved-=OnSample;
        IsPublishing=false;StatusText="ROS measurement STOPPED (previously queued bytes cannot be recalled)";
    }
    public void AcceptSampleForVerification(IReadOnlyDictionary<string,string> row,double[] pointOffset){Forward(row,pointOffset);}
    private void OnSample(IReadOnlyDictionary<string,string> row){Forward(row,measurement.MeasurementPointOffsetMeters);}
    private void Forward(IReadOnlyDictionary<string,string> row,double[] pointOffset)
    {
        if(!enablePublishing){if(IsPublishing)StopPublishing();return;}
        if(!IsPublishing)return;
        try {
            if(transport==null){
                if(existingConnection==null){var found=FindObjectsByType<ROSConnection>(FindObjectsSortMode.None);if(found.Length==1)existingConnection=found[0];}
                if(existingConnection!=null)transport=new ExistingConnectionTransport(existingConnection);
            }
            if(transport==null||!transport.Ready){skipped++;StatusText="N/A: existing ROS connection not ready; no connection created";return;}
            var packet=encoder.Encode(row,pointOffset,MeasurementCsv.MonotonicNs(),skipped);
            if(registeredTopic!=packet.topic){transport.Register(packet.topic);registeredTopic=packet.topic;}
            if(!transport.Ready){skipped++;StatusText="N/A: waiting for publisher registration to settle";return;}
            transport.Enqueue(packet.topic,JsonUtility.ToJson(packet));EnqueuedCount++;
            StatusText="ENQUEUED "+packet.role+" n="+EnqueuedCount+" valid="+packet.valid_data+" (delivery unacknowledged)";
        } catch(Exception ex){StopPublishing();StatusText="N/A: measurement publishing stopped: "+ex.Message;Debug.LogWarning("[PhotonBottleTelemetry] "+StatusText);}
    }
    private void OnDisable(){StopPublishing();}
    private sealed class ExistingConnectionTransport : IMeasurementRosTransport
    {
        private readonly ROSConnection connection;
        private readonly HashSet<string> ownedTopics=new HashSet<string>();
        private long readyAfter;
        public ExistingConnectionTransport(ROSConnection value){connection=value;}
        public bool Ready => connection!=null&&connection.isActiveAndEnabled&&connection.HasConnectionThread&&!connection.HasConnectionError&&connection.LastMessageReceivedRealtime>0&&MeasurementCsv.MonotonicNs()>=readyAfter;
        public void Register(string topic){
            if(topic!=PhotonBottleTelemetryEncoder.TopicA&&topic!=PhotonBottleTelemetryEncoder.TopicB)throw new ArgumentException("Reserved measurement topics only");
            if(connection.GetTopic(topic)!=null){if(ownedTopics.Contains(topic))return;throw new InvalidOperationException("Topic already registered; prevent competing publisher: "+topic);}
            connection.RegisterPublisher(topic,"std_msgs/String",1,false);
            ownedTopics.Add(topic);readyAfter=MeasurementCsv.MonotonicNs()+500000000L;
        }
        public void Enqueue(string topic,string json){if(!Ready)throw new InvalidOperationException("Existing connection lost");connection.Publish(topic,new StringMsg(json));}
    }
}
