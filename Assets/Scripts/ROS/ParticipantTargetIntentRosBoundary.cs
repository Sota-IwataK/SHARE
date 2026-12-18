using System;
using RosMessageTypes.ShareSemanticInterfaces;
using Unity.Robotics.ROSTCPConnector;
using UnityEngine;

/// <summary>Maps the validated internal decision to the officially generated ROS type.</summary>
public static class ParticipantTargetIntentRosMapper
{
    public static ParticipantTargetIntentMsg ToMessage(ParticipantTargetIntentData intent)
    {
        return new ParticipantTargetIntentMsg(
            intent.ParticipantId,
            intent.InputWriter,
            intent.InputSession,
            intent.InputSequence,
            intent.InputClockDomain,
            intent.InputTimestampNs,
            intent.Selected,
            intent.SourceId,
            intent.SessionId,
            intent.ObjectId);
    }
}

public interface IParticipantTargetIntentWireTransport
{
    bool TryPublish(string topic, ParticipantTargetIntentMsg message, out string reason);
}

/// <summary>
/// ROS-TCP transport. Constructed only after the disabled-by-default component is enabled
/// and an explicit select or clear is submitted.
/// </summary>
public sealed class RosTcpParticipantTargetIntentSink : IParticipantTargetIntentSink
{
    private readonly IParticipantTargetIntentWireTransport transport;

    public RosTcpParticipantTargetIntentSink()
        : this(new RosTcpParticipantTargetIntentTransport())
    {
    }

    public RosTcpParticipantTargetIntentSink(IParticipantTargetIntentWireTransport transport)
    {
        this.transport = transport;
    }

    public bool TryEmit(string topic, ParticipantTargetIntentData intent, out string reason)
    {
        if (!ParticipantTargetIntentBuilder.MatchesParticipantTopic(intent.ParticipantId, topic)
            || string.IsNullOrWhiteSpace(intent.InputWriter)
            || string.IsNullOrWhiteSpace(intent.InputSession)
            || string.IsNullOrWhiteSpace(intent.InputClockDomain)
            || (intent.Selected
                ? string.IsNullOrWhiteSpace(intent.SourceId)
                    || string.IsNullOrWhiteSpace(intent.SessionId)
                : !string.IsNullOrEmpty(intent.SourceId)
                    || !string.IsNullOrEmpty(intent.SessionId)
                    || intent.ObjectId != 0UL))
        {
            reason = "IntentWireInvalid";
            return false;
        }
        if (transport == null)
        {
            reason = "RosTransportUnavailable";
            return false;
        }
        return transport.TryPublish(
            topic, ParticipantTargetIntentRosMapper.ToMessage(intent), out reason);
    }
}

public sealed class RosTcpParticipantTargetIntentTransport : IParticipantTargetIntentWireTransport
{
    private const float RegistrationSettleSeconds = 0.5f;
    private ROSConnection ros;
    private string registeredTopic;
    private float readyAtRealtime;

    public bool TryPublish(string topic, ParticipantTargetIntentMsg message, out string reason)
    {
        if (!Application.isPlaying)
        {
            reason = "RosTransportRequiresPlayMode";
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
            if (ros == null)
            {
                ros = ROSConnection.GetOrCreateInstance();
            }
            if (ros == null || ros.HasConnectionError)
            {
                reason = "RosConnectionUnavailable";
                return false;
            }
            if (registeredTopic == null)
            {
                Ros2MessageRegistryCompatibility.EnsureRegistered();
                ParticipantTargetIntentMsg.Register();
                ros.RegisterPublisher<ParticipantTargetIntentMsg>(topic, 10, false);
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
