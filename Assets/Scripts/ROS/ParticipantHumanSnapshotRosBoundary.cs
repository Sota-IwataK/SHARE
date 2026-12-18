using System;
using RosMessageTypes.ShareSemanticInterfaces;
using RosMessageTypes.Geometry;
using Unity.Robotics.ROSTCPConnector;
using UnityEngine;

/// <summary>Validates and maps one local-world snapshot without changing its clock or coordinates.</summary>
public static class ParticipantHumanSnapshotMessageBuilder
{
    public static bool MatchesParticipantTopic(string participantId, string topic)
    {
        return (participantId == "user_1" && topic == "/share/users/user_1/human_snapshot")
            || (participantId == "user_2" && topic == "/share/users/user_2/human_snapshot");
    }

    public static bool TryBuild(HumanSnapshotData snapshot, string topic,
        out ParticipantHumanSnapshotMsg message, out string reason)
    {
        message = null;
        if (!snapshot.SnapshotValid || !MatchesParticipantTopic(snapshot.ParticipantId, topic)
            || string.IsNullOrWhiteSpace(snapshot.WriterId)
            || string.IsNullOrWhiteSpace(snapshot.WriterSession)
            || string.IsNullOrWhiteSpace(snapshot.ClockDomain)
            || string.IsNullOrWhiteSpace(snapshot.FrameId)
            || string.IsNullOrWhiteSpace(snapshot.FrameSession)
            || !Finite(snapshot.HeadPosition) || !Finite(snapshot.HeadForward)
            || !Finite(snapshot.MiddleProximalPosition) || !Finite(snapshot.ThumbTipPosition)
            || !Finite(snapshot.IndexTipPosition)
            || snapshot.HeadForward.sqrMagnitude < 1e-12f)
        {
            reason = "HumanSnapshotWireInvalid";
            return false;
        }

        message = new ParticipantHumanSnapshotMsg(
            snapshot.ParticipantId, snapshot.WriterId, snapshot.WriterSession,
            snapshot.Sequence, snapshot.ClockDomain, snapshot.SourceTimestampNs,
            snapshot.FrameId, snapshot.FrameSession,
            Point(snapshot.HeadPosition), Vector(snapshot.HeadForward),
            Point(snapshot.MiddleProximalPosition), Point(snapshot.ThumbTipPosition),
            Point(snapshot.IndexTipPosition));
        reason = "Built";
        return true;
    }

    private static bool Finite(Vector3 value)
    {
        return !float.IsNaN(value.x) && !float.IsInfinity(value.x)
            && !float.IsNaN(value.y) && !float.IsInfinity(value.y)
            && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
    }

    private static PointMsg Point(Vector3 value)
    {
        return new PointMsg(value.x, value.y, value.z);
    }

    private static Vector3Msg Vector(Vector3 value)
    {
        return new Vector3Msg(value.x, value.y, value.z);
    }
}

public interface IHumanSnapshotTransport
{
    bool TryPublish(string topic, ParticipantHumanSnapshotMsg message, out string reason);
}

public sealed class RosTcpHumanSnapshotSink : IHumanSnapshotSink
{
    private readonly IHumanSnapshotTransport transport;

    public RosTcpHumanSnapshotSink() : this(new RosTcpHumanSnapshotTransport()) { }

    public RosTcpHumanSnapshotSink(IHumanSnapshotTransport transport)
    {
        this.transport = transport;
    }

    public bool TryEmit(string topic, HumanSnapshotData snapshot, out string reason)
    {
        if (!ParticipantHumanSnapshotMessageBuilder.TryBuild(
            snapshot, topic, out ParticipantHumanSnapshotMsg message, out reason))
            return false;
        if (transport == null)
        {
            reason = "HumanSnapshotTransportUnavailable";
            return false;
        }
        return transport.TryPublish(topic, message, out reason);
    }
}

/// <summary>Registers one typed publisher for one participant and queues validated messages.</summary>
public sealed class RosTcpHumanSnapshotTransport : IHumanSnapshotTransport
{
    private const float RegistrationSettleSeconds = 0.5f;
    private ROSConnection ros;
    private string registeredTopic;
    private float readyAtRealtime;

    public bool TryPublish(string topic, ParticipantHumanSnapshotMsg message, out string reason)
    {
        if (message == null || !ParticipantHumanSnapshotMessageBuilder.MatchesParticipantTopic(
            message.participant_id, topic))
        {
            reason = "ParticipantTopicMismatch";
            return false;
        }
        if (!Application.isPlaying)
        {
            reason = "RosTransportRequiresPlayMode";
            return false;
        }
        if (registeredTopic != null && !string.Equals(registeredTopic, topic, StringComparison.Ordinal))
        {
            reason = "ParticipantTopicChangedWithinPublisherLifetime";
            return false;
        }
        try
        {
            if (ros == null)
                ros = ROSConnection.GetOrCreateInstance();
            if (ros == null || ros.HasConnectionError)
            {
                reason = "RosConnectionUnavailable";
                return false;
            }
            if (registeredTopic == null)
            {
                Ros2MessageRegistryCompatibility.EnsureRegistered();
                ParticipantHumanSnapshotMsg.Register();
                ros.RegisterPublisher<ParticipantHumanSnapshotMsg>(topic, 10, false);
                registeredTopic = topic;
                readyAtRealtime = Time.realtimeSinceStartup + RegistrationSettleSeconds;
                reason = "PublisherRegistrationPending";
                return false;
            }
            if (Time.realtimeSinceStartup < readyAtRealtime)
            {
                reason = "PublisherRegistrationPending";
                return false;
            }
            ros.Publish(topic, message);
            reason = "RosPublishQueued";
            return true;
        }
        catch (Exception exception)
        {
            reason = "RosPublishFailed:" + exception.GetType().Name;
            return false;
        }
    }
}
