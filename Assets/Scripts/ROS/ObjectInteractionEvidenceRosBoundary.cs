using System;
using RosMessageTypes.ShareSemanticInterfaces;
using Unity.Robotics.ROSTCPConnector;
using UnityEngine;

/// <summary>Only maps already validated evidence to the official generated ROS type.</summary>
public static class ObjectInteractionEvidenceMessageBuilder
{
    public static bool TryBuild(ObjectInteractionEvidenceData evidence, string topic,
        out ParticipantBottleInteractionEvidenceMsg message, out string reason)
    {
        message = null;
        if (!ObjectInteractionEvidenceContract.IsValid(evidence, topic))
        {
            reason = "InteractionWireInvalid";
            return false;
        }
        message = new ParticipantBottleInteractionEvidenceMsg(
            evidence.ParticipantId, evidence.WriterId, evidence.WriterSession,
            evidence.Sequence, evidence.ClockDomain, evidence.SourceTimestampNs,
            evidence.Identity.SourceId, evidence.Identity.SessionId, evidence.Identity.ObjectId,
            (byte)evidence.State, (byte)evidence.Source);
        reason = "Built";
        return true;
    }
}

public interface IObjectInteractionWireTransport
{
    bool TryPublish(string topic, ParticipantBottleInteractionEvidenceMsg message,
        out string reason);
}

public sealed class RosTcpObjectInteractionEvidenceSink : IObjectInteractionEvidenceSink
{
    private readonly IObjectInteractionWireTransport transport;

    public RosTcpObjectInteractionEvidenceSink()
        : this(new RosTcpObjectInteractionEvidenceTransport()) { }

    public RosTcpObjectInteractionEvidenceSink(IObjectInteractionWireTransport transport)
    {
        this.transport = transport;
    }

    public bool TryEmit(string topic, ObjectInteractionEvidenceData evidence, out string reason)
    {
        if (!ObjectInteractionEvidenceMessageBuilder.TryBuild(
            evidence, topic, out ParticipantBottleInteractionEvidenceMsg message, out reason))
            return false;
        if (transport == null)
        {
            reason = "RosTransportUnavailable";
            return false;
        }
        return transport.TryPublish(topic, message, out reason);
    }
}

/// <summary>One typed ROS publisher per local participant writer session.</summary>
public sealed class RosTcpObjectInteractionEvidenceTransport : IObjectInteractionWireTransport
{
    private readonly IObjectInteractionRosClient client;
    private string registeredTopic;

    public RosTcpObjectInteractionEvidenceTransport()
        : this(new ObjectInteractionRosConnectionClient()) { }

    public RosTcpObjectInteractionEvidenceTransport(IObjectInteractionRosClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public bool TryPublish(string topic, ParticipantBottleInteractionEvidenceMsg message,
        out string reason)
    {
        if (message == null || !ObjectInteractionEvidenceContract.MatchesTopic(
            message.participant_id, topic))
        {
            reason = "ParticipantTopicMismatch";
            return false;
        }
        if (registeredTopic != null
            && !string.Equals(registeredTopic, topic, StringComparison.Ordinal))
        {
            reason = "ParticipantTopicChangedWithinPublisherLifetime";
            return false;
        }
        try
        {
            if (!client.TryPrepare(out reason))
                return false;
            if (registeredTopic == null)
            {
                Ros2MessageRegistryCompatibility.EnsureRegistered();
                ParticipantBottleInteractionEvidenceMsg.Register();
                // ROS-TCP Connector queues the registration command before this message
                // in its FIFO outgoing queue. Do not drop a short enter/exit episode.
                client.RegisterPublisher(topic, 64, false);
                registeredTopic = topic;
            }
            client.Publish(topic, message);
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

/// <summary>Typed connection seam; the transport ordering is shared by production and tests.</summary>
public interface IObjectInteractionRosClient
{
    bool TryPrepare(out string reason);
    void RegisterPublisher(string topic, int queueSize, bool latch);
    void Publish(string topic, ParticipantBottleInteractionEvidenceMsg message);
}

internal sealed class ObjectInteractionRosConnectionClient : IObjectInteractionRosClient
{
    private ROSConnection ros;

    public bool TryPrepare(out string reason)
    {
        if (!Application.isPlaying)
        {
            reason = "RosTransportRequiresPlayMode";
            return false;
        }
        if (ros == null)
            ros = ROSConnection.GetOrCreateInstance();
        reason = ros != null && !ros.HasConnectionError
            ? "RosConnectionReady" : "RosConnectionUnavailable";
        return ros != null && !ros.HasConnectionError;
    }

    public void RegisterPublisher(string topic, int queueSize, bool latch)
    {
        ros.RegisterPublisher<ParticipantBottleInteractionEvidenceMsg>(topic, queueSize, latch);
    }

    public void Publish(string topic, ParticipantBottleInteractionEvidenceMsg message)
    {
        ros.Publish(topic, message);
    }
}
