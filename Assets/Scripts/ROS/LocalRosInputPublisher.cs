using System;
using Unity.Robotics.ROSTCPConnector;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEngine;
using RosMessageTypes.Geometry;

/// <summary>One consistent route, registration and connection check for local inputs.</summary>
public sealed class LocalRosInputPublisher
{
    public readonly RosInputTopicKey Key;
    public ROSConnection Ros { get; private set; }
    public string Topic { get; private set; }
    public string MessageType { get; private set; }
    public bool Registered { get; private set; }
    public string Reason { get; private set; } = "Not registered.";
    public int BindingRevision { get; private set; }
    int lastConnectionEpoch=-1, lastRoutingRevision=-1;
    float readyAt;
    public LocalRosInputPublisher(RosInputTopicKey key) { Key=key; }

    public void Ensure<T>(string legacyTopic, int queueSize=10) where T : Message
    {
        if (!Application.isPlaying) return;
        Ros ??= ROSConnection.GetOrCreateInstance();
        if (!RosTopicProvider.TryResolveTopic(Key,legacyTopic,out string topic,out string reason)) {
            Topic=string.Empty; Registered=false; Reason=reason;
            ShareInputMetrics.Binding(Key,Topic,MessageType,false); return;
        }
        if (Ros == null) { Registered=false; Reason="ROSConnection is missing."; return; }
        Ros2MessageRegistryCompatibility.EnsureRegistered();
        MessageType=MessageRegistry.GetRosMessageName<T>();
        bool changed=Topic != topic || lastConnectionEpoch != Ros.ConnectionEpoch
            || lastRoutingRevision != RosTopicProvider.RoutingRevision;
        if (changed) {
            Topic=topic; lastConnectionEpoch=Ros.ConnectionEpoch;
            lastRoutingRevision=RosTopicProvider.RoutingRevision;
            BindingRevision++; readyAt=Time.realtimeSinceStartup+0.5f;
        }
        ShareInputSession.Bind(Key,Topic);
        RosTopicState state=Ros.GetTopic(Topic);
        if (state != null && state.IsPublisher && state.RosMessageName != MessageType) {
            Registered=false; Reason="Publisher message type conflicts with the existing topic.";
            ShareInputMetrics.Binding(Key,Topic,MessageType,false); return;
        }
        if (state == null || !state.IsPublisher) state=Ros.RegisterPublisher<T>(Topic,Mathf.Max(1,queueSize),false);
        Registered=state.IsPublisher;
        ShareInputMetrics.Binding(Key,Topic,MessageType,Registered);
        Ready(false,out _);
    }
    public bool Ready(bool neutralStop, out string reason)
    {
        reason=string.Empty;
        if (Ros == null || !Registered || string.IsNullOrEmpty(Topic)) reason="Publisher is not registered.";
        else if (!RosTopicProvider.CanPublish(Key,out reason)) { }
        else if (!ShareInputSession.Ready(Key,neutralStop,out reason)) { }
        else if (!Ros.HasConnectionThread || !Ros.IsTransportConnected || !Ros.ProtocolConfirmed || Ros.HasConnectionError)
            reason="Waiting for the ROS2 connection and handshake.";
        else if (Time.realtimeSinceStartup < readyAt) reason="Waiting for publisher registration to settle.";
        Reason=reason;
        return string.IsNullOrEmpty(reason);
    }
    public bool TryPublish(Message message, bool neutralStop=false)
    {
        ShareInputMetrics.Attempt(Key);
        if (!Ready(neutralStop,out string reason)) {
            ShareInputMetrics.Reject(Key,reason); return false;
        }
        // Palm's existing source reuses its message. The I/O queue must own an immutable sample.
        return Ros.TryPublish(Topic,message is PoseStampedMsg pose ? CopyPose(pose) : message);
    }
    public static PoseStampedMsg CopyPose(PoseStampedMsg value)
    {
        var copy=new PoseStampedMsg();
        copy.header.frame_id=value.header.frame_id;
        copy.header.stamp.sec=value.header.stamp.sec; copy.header.stamp.nanosec=value.header.stamp.nanosec;
#if !ROS2
        copy.header.seq=value.header.seq;
#endif
        copy.pose.position.x=value.pose.position.x; copy.pose.position.y=value.pose.position.y; copy.pose.position.z=value.pose.position.z;
        copy.pose.orientation.x=value.pose.orientation.x; copy.pose.orientation.y=value.pose.orientation.y;
        copy.pose.orientation.z=value.pose.orientation.z; copy.pose.orientation.w=value.pose.orientation.w;
        return copy;
    }
}
