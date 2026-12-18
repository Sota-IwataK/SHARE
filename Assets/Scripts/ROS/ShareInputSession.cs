using System;
using System.Collections.Concurrent;
using System.Threading;
using RosMessageTypes.Geometry;
using RosMessageTypes.Std;
using Unity.Robotics.ROSTCPConnector;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEngine;

/// <summary>Publishes immutable permission snapshots to the ROS I/O thread.</summary>
public static class ShareInputSession
{
    sealed class Snapshot
    {
        public readonly long Epoch;
        public readonly ROSConnection Transport;
        public readonly string Palm, Gripper, Mecanum, Reason;
        public readonly bool ActiveAllowed, StopAllowed;
        public Snapshot(long epoch, ROSConnection transport, string palm, string gripper, string mecanum,
            bool active, bool stop, string reason)
        { Epoch=epoch; Transport=transport; Palm=palm; Gripper=gripper; Mecanum=mecanum;
          ActiveAllowed=active; StopAllowed=stop; Reason=reason; }
        public string Topic(int index) => index == 0 ? Palm : index == 1 ? Gripper : Mecanum;
    }
    static readonly ConcurrentDictionary<string, int> knownTopics = new ConcurrentDictionary<string, int>();
    static readonly ConcurrentDictionary<string, string> rejections = new ConcurrentDictionary<string, string>();
    static readonly string[] legacy = { "/palm_pose", "/grasp_command", "/amir/right_hand_mecanum_input" };
    static Snapshot current = new Snapshot(0, null, null, null, null, false, false, "Not configured");
    static long epoch;
    static string signature;
    public static ShareInputProfile Profile { get; private set; }
    public static bool Managed { get; private set; }
    public static string ProfileError { get; private set; }
    public static long Epoch => Volatile.Read(ref current).Epoch;
    public static bool ActiveAllowed => Volatile.Read(ref current).ActiveAllowed;
    public static string CurrentReason => Volatile.Read(ref current).Reason;

    public static void Initialize(bool managed)
    {
        Managed=managed; Profile=null; ProfileError="Input profile is missing."; epoch=0; signature=null;
        legacy[0]="/palm_pose"; legacy[1]="/grasp_command"; legacy[2]="/amir/right_hand_mecanum_input";
        knownTopics.Clear(); rejections.Clear(); ShareInputMetrics.Reset();
        ShareInputMetrics.AdditionalClassifier = t => knownTopics.TryGetValue(t, out int index) ? index : -1;
        current = new Snapshot(0, null, null, null, null, false, false, ProfileError);
        if (!managed) return;
        RosTransportHooks.ConfigureBeforeConnect = ConfigureTransport;
        RosTransportHooks.AllowEnqueue = (topic,message) => Decide(topic,message,Epoch,false);
        RosTransportHooks.CaptureStamp = topic => ShareInputMetrics.TopicIndex(topic) >= 0 ? Epoch : 0;
        RosTransportHooks.AllowWire = (topic,message,stamp) => Decide(topic,message,stamp,true);
        RosTransportHooks.Enqueued = ShareInputMetrics.Enqueued;
        RosTransportHooks.Written = ShareInputMetrics.Written;
        RosTransportHooks.PublisherRegistered = ShareInputMetrics.Registration;
        RosTransportHooks.Rejected = (topic,scope) => ShareInputMetrics.Reject(topic,
            rejections.TryGetValue(topic, out string reason) ? reason : scope);
        RosTopicProvider.RoutingInvalidated += Invalidate;
    }
    public static void SetProfile(ShareInputProfile profile, string error = null)
    {
        ShareInputProfile previous=Profile;
        bool changesPermission=previous == null || profile == null || !previous.SameIdentityAndEndpoint(profile)
            || previous.mode != profile.mode || previous.room != profile.room
            || previous.armInputs != profile.armInputs || previous.worldLock != profile.worldLock;
        Profile=profile; ProfileError=error ?? string.Empty;
        // Merely advancing a measurement stage must not interrupt an already active operator.
        if (changesPermission) Invalidate(profile == null ? ProfileError : "Input profile changed.");
    }
    public static void ConfigureTransport(ROSConnection ros)
    {
        if (Profile == null || !Profile.Validate(out _)) { ros.ConnectOnStart=false; return; }
        ros.RosIPAddress=Profile.rosIp; ros.RosPort=Profile.rosPort; ros.ConnectOnStart=true;
    }
    public static void Invalidate(string reason)
    {
        Snapshot previous=Volatile.Read(ref current);
        Volatile.Write(ref current, new Snapshot(Interlocked.Increment(ref epoch), previous.Transport,
            previous.Palm, previous.Gripper, previous.Mecanum, false, false, reason));
        signature=null;
    }
    public static void PauseActive(string reason)
    {
        if (!Managed) return;
        Snapshot previous=Volatile.Read(ref current);
        Volatile.Write(ref current,new Snapshot(Interlocked.Increment(ref epoch),previous.Transport,
            previous.Palm,previous.Gripper,previous.Mecanum,false,previous.StopAllowed,reason));
        signature=null;
    }
    public static void Bind(RosInputTopicKey key, string topic)
    {
        int index=ShareInputMetrics.Index(key);
        if (index < 0 || string.IsNullOrEmpty(topic)) return;
        knownTopics[topic]=index;
        if (!RosTopicProvider.SharedModeSelected && legacy[index] != topic) {
            legacy[index]=topic; Invalidate("Solo topic changed.");
        }
    }
    public static string Topic(RosInputTopicKey key)
    {
        int index=ShareInputMetrics.Index(key);
        return index < 0 ? null : Volatile.Read(ref current).Topic(index);
    }
    public static bool Ready(RosInputTopicKey key, bool neutralStop, out string reason)
    {
        if (!Managed) { reason=string.Empty; return true; }
        Snapshot snap=Volatile.Read(ref current);
        bool permitted=neutralStop && key == RosInputTopicKey.RightHandMecanumInput ? snap.StopAllowed : snap.ActiveAllowed;
        if (!permitted) { reason=snap.Reason; return false; }
        if (!Connected(snap.Transport)) { reason="Waiting for the ROS2 connection and handshake."; return false; }
        reason=string.Empty; return true;
    }
    static bool Connected(ROSConnection ros) => !ReferenceEquals(ros,null) && ros.HasConnectionThread
        && ros.IsTransportConnected && ros.ProtocolConfirmed && !ros.HasConnectionError;

    /// <summary>Main-thread only. A remote player's readiness is deliberately absent.</summary>
    public static void Refresh(ROSConnection ros, bool focused, bool alignmentReady, int alignmentEpoch,
        int connectionCount, bool duplicateSources, bool rosCalibrationReady=true, bool sessionReady=true)
    {
        if (!Managed) return;
        ShareInputProfile profile=Profile;
        bool shared=RosTopicProvider.SharedModeSelected;
        string reason=ProfileError;
        bool permitted=profile != null && profile.Validate(out reason);
        if (permitted && (ros == null || ros.RosIPAddress != profile.rosIp || ros.RosPort != profile.rosPort)) {
            permitted=false; reason="ROS endpoint does not match this Quest profile.";
        }
        if (permitted && connectionCount != 1) { permitted=false; reason="Exactly one ROSConnection is required."; }
        if (permitted && duplicateSources) { permitted=false; reason="Multiple active input publishers detected."; }
        if (permitted && shared) {
            permitted=RosTopicProvider.CanPublish(RosInputTopicKey.PalmPose,out reason);
            NetworkUserAvatar local=NetworkUserAvatar.Local;
            if (permitted && (local.ParticipantId != profile.Participant
                || local.RobotTarget != SharedMRRobotTarget.Amir || local.CurrentRole != SharedUserRole.ManipulatorOperator)) {
                permitted=false; reason="Local participant, RobotTarget or role does not match this Quest profile.";
            }
        }
        bool stop=permitted;
        bool active=permitted && profile.armInputs && focused && sessionReady && rosCalibrationReady && (!profile.worldLock || alignmentReady);
        if (permitted && !active) reason=!profile.armInputs ? "Inputs are disarmed."
            : !focused ? "Headset focus is paused." : !sessionReady ? "Session change is pending or failed."
            : !rosCalibrationReady ? "Tracking space changed; confirm ROS calibration."
            : "Waiting for local World Lock alignment.";
        if (active) reason=Connected(ros) ? string.Empty : "Waiting for the ROS2 connection and handshake.";
        string palm=legacy[0], gripper=legacy[1], mecanum=legacy[2];
        if (shared && profile != null) {
            PhotonSharedMRSessionSettings.TryGetRosUserId(profile.Participant,out string user);
            palm=RosTopicProvider.BuildSharedTopic(user,RosInputTopicKey.PalmPose);
            gripper=RosTopicProvider.BuildSharedTopic(user,RosInputTopicKey.GripperCommand);
            mecanum=RosTopicProvider.BuildSharedTopic(user,RosInputTopicKey.RightHandMecanumInput);
        }
        string next=shared+"|"+palm+"|"+gripper+"|"+mecanum+"|"+active+"|"+stop+"|"
            +RosTopicProvider.RoutingRevision+"|"+(ros != null ? ros.ConnectionEpoch : -1)+"|"
            +Connected(ros)+"|"+alignmentEpoch+"|"+reason;
        if (next != signature) { Interlocked.Increment(ref epoch); signature=next; }
        Volatile.Write(ref current,new Snapshot(Interlocked.Read(ref epoch),ros,palm,gripper,mecanum,active,stop,reason));
    }
    static bool Decide(string topic, Message message, long stamp, bool wire)
    {
        int index=ShareInputMetrics.TopicIndex(topic);
        if (index < 0 || !Managed) return true;
        Snapshot snap=Volatile.Read(ref current);
        string reason=null;
        bool neutral=message is Float32MultiArrayMsg stopped && IsStop(stopped);
        if (topic != snap.Topic(index)) reason="Topic does not belong to the current local route.";
        // An old zero STOP can only halt this same still-authorized route. Stale ACTIVE is always discarded.
        else if (wire && stamp != snap.Epoch && !(index == 2 && neutral)) reason="Queued input belongs to an earlier route or permission epoch.";
        else if (!ValidPayload(index,message)) reason="Input payload has an invalid type or value.";
        else if (!(index == 2 && neutral ? snap.StopAllowed : snap.ActiveAllowed)) reason=snap.Reason;
        else if (!Connected(snap.Transport)) reason="ROS2 transport is not ready.";
        if (reason == null) return true;
        rejections[topic]=string.IsNullOrEmpty(reason) ? "Input permission denied." : reason;
        return false;
    }
    public static bool IsStop(Float32MultiArrayMsg message) => message.data != null && message.data.Length == 4
        && message.data[0] == 0 && message.data[1] == 0 && message.data[2] == 0 && message.data[3] == 0;
    public static bool ValidPayload(int index, Message message)
    {
        if (index == 1) return message is StringMsg command && (command.data == "open" || command.data == "close");
        if (index == 2) {
            if (!(message is Float32MultiArrayMsg input) || input.data == null || input.data.Length != 4) return false;
            foreach(float value in input.data) if(float.IsNaN(value)||float.IsInfinity(value)) return false;
            return input.data[0] == 1 || IsStop(input);
        }
        if (!(message is PoseStampedMsg pose) || pose.header == null || pose.pose == null
            || pose.pose.position == null || pose.pose.orientation == null) return false;
        var p=pose.pose.position; var q=pose.pose.orientation;
        return Finite(p.x)&&Finite(p.y)&&Finite(p.z)&&Finite(q.x)&&Finite(q.y)&&Finite(q.z)&&Finite(q.w);
    }
    static bool Finite(double value) => !double.IsNaN(value)&&!double.IsInfinity(value);
}
