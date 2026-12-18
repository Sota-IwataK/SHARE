using System;
using MixedReality.Toolkit;
using MixedReality.Toolkit.Input;
using MixedReality.Toolkit.Subsystems;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR;

public interface IHumanSnapshotSink
{
    // Implementations must accept the entire immutable snapshot or reject it.
    bool TryEmit(string topic, HumanSnapshotData snapshot, out string reason);
}

public static class HumanSnapshotAuthority
{
    public static bool CanPublish(bool localInputAuthority, bool networkReady,
        SharedMRParticipantId participant, ShareDeviceType deviceType,
        SharedUserRole role, SharedMRRobotTarget robotTarget)
    {
        return localInputAuthority && networkReady
            && (participant == SharedMRParticipantId.User1 || participant == SharedMRParticipantId.User2)
            && (deviceType == ShareDeviceType.QuestStandalone || deviceType == ShareDeviceType.QuestLink)
            && role != SharedUserRole.Supervisor && robotTarget != SharedMRRobotTarget.Observer;
    }

    public static bool TryTopic(SharedMRParticipantId participant, out string topic)
    {
        topic = null;
        if (participant != SharedMRParticipantId.User1 && participant != SharedMRParticipantId.User2
            || !PhotonSharedMRSessionSettings.TryGetRosUserId(participant, out string rosId))
            return false;
        topic = "/share/users/" + rosId + "/human_snapshot";
        return true;
    }
}

/// <summary>Offline-testable sink boundary for valid, participant-scoped snapshots.</summary>
public sealed class HumanSnapshotDispatcher
{
    private readonly HumanSnapshotSampler sampler;
    private readonly IHumanSnapshotSink sink;
    private readonly string topic;

    public ulong InvalidCount { get; private set; }
    public ulong AcceptedCount { get; private set; }
    public ulong TransportRejectedCount { get; private set; }

    public HumanSnapshotDispatcher(SharedMRParticipantId participant,
        HumanSnapshotSampler sampler, IHumanSnapshotSink sink)
    {
        if (!HumanSnapshotAuthority.TryTopic(participant, out topic))
            throw new ArgumentException("Invalid participant topic", nameof(participant));
        this.sampler = sampler ?? throw new ArgumentNullException(nameof(sampler));
        this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
    }

    public bool TryProduce(SharedMRParticipantId currentParticipant, out string reason)
    {
        if (!sampler.TrySample(currentParticipant, out HumanSnapshotData snapshot, out reason))
        {
            InvalidCount++;
            return false;
        }
        if (!sink.TryEmit(topic, snapshot, out reason))
        {
            TransportRejectedCount++;
            return false;
        }
        AcceptedCount++;
        reason = "Accepted";
        return true;
    }
}

/// <summary>Reads the Main Camera and three left-hand joints in one producer call.</summary>
public sealed class QuestHumanSnapshotSource : IHumanSnapshotSource
{
    private readonly Transform head;
    private readonly IHandsAggregatorSubsystem hands;

    public QuestHumanSnapshotSource(Transform head, IHandsAggregatorSubsystem hands)
    {
        this.head = head;
        this.hands = hands;
    }

    public bool TryGetHead(out Vector3 position, out Vector3 forward)
    {
        position = default;
        forward = default;
        if (head == null)
            return false;
        InputDevice device = InputDevices.GetDeviceAtXRNode(XRNode.Head);
        if (!device.isValid
            || !device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked
            || !device.TryGetFeatureValue(CommonUsages.trackingState, out InputTrackingState state)
            || (state & (InputTrackingState.Position | InputTrackingState.Rotation))
                != (InputTrackingState.Position | InputTrackingState.Rotation))
            return false;
        position = head.position;
        forward = head.forward;
        return true;
    }

    public bool TryGetMiddleProximal(out Vector3 position)
    {
        return TryGetJoint(TrackedHandJoint.MiddleProximal, out position);
    }

    public bool TryGetThumbTip(out Vector3 position)
    {
        return TryGetJoint(TrackedHandJoint.ThumbTip, out position);
    }

    public bool TryGetIndexTip(out Vector3 position)
    {
        return TryGetJoint(TrackedHandJoint.IndexTip, out position);
    }

    private bool TryGetJoint(TrackedHandJoint joint, out Vector3 position)
    {
        position = default;
        if (hands == null || !hands.running
            || !hands.TryGetJoint(joint, XRNode.LeftHand, out HandJointPose pose))
            return false;
        position = pose.Position;
        return true;
    }
}

/// <summary>
/// Disabled by default. A typed ROS sink is created only for an explicitly enabled local producer.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(NetworkUserAvatar))]
public sealed class HumanSnapshotTelemetryProducer : MonoBehaviour
{
    [SerializeField] private bool enableHumanSnapshotProducer = false;
    [SerializeField] private string configuredWriterId = string.Empty;
    [SerializeField, Min(1f)] private float publishRateHz = 30f;

    private NetworkUserAvatar avatar;
    private HumanSnapshotSampler sampler;
    private HumanSnapshotDispatcher dispatcher;
    private IHumanSnapshotSink offlineSink;
    private SharedMRParticipantId boundParticipant;
    private string boundWriterId;
    private Transform boundHead;
    private XROrigin xrOrigin;
    private XRInputSubsystem xrInput;
    private Vector3 lastOriginPosition;
    private Quaternion lastOriginRotation;
    private Vector3 lastOriginScale;
    private Vector3 lastOffsetPosition;
    private Quaternion lastOffsetRotation;
    private Vector3 lastOffsetScale;
    private TrackingOriginModeFlags lastTrackingMode;
    private bool hasOriginPose;
    private double nextSampleTime;

    public bool ProducerEnabled => enableHumanSnapshotProducer;
    public ulong AcceptedCount => dispatcher != null ? dispatcher.AcceptedCount : 0UL;
    public ulong InvalidCount => dispatcher != null ? dispatcher.InvalidCount : 0UL;
    public ulong TransportRejectedCount => dispatcher != null ? dispatcher.TransportRejectedCount : 0UL;
    public string WriterSession => sampler != null ? sampler.WriterSession : string.Empty;
    public string FrameSession => sampler != null ? sampler.FrameSession : string.Empty;

    private void Awake()
    {
        avatar = GetComponent<NetworkUserAvatar>();
    }

    private void OnDisable()
    {
        RetireSession();
    }

    private void RetireSession()
    {
        if (dispatcher != null)
            Debug.Log("[HumanSnapshot] Writer session retired writer=" + boundWriterId
                + " participant=" + boundParticipant + " session=" + sampler.WriterSession
                + " accepted=" + dispatcher.AcceptedCount + " invalid=" + dispatcher.InvalidCount
                + " transportRejected=" + dispatcher.TransportRejectedCount, this);
        if (xrInput != null)
            xrInput.trackingOriginUpdated -= OnTrackingOriginUpdated;
        xrInput = null;
        dispatcher = null;
        sampler = null;
        boundHead = null;
        boundWriterId = null;
        hasOriginPose = false;
    }

    private void Update()
    {
        if (!enableHumanSnapshotProducer)
            return;
        if (avatar == null || !HumanSnapshotAuthority.CanPublish(
                avatar.IsLocalUser, avatar.IsNetworkStateReady, avatar.ParticipantId,
                avatar.DeviceType, avatar.CurrentRole, avatar.RobotTarget))
        {
            if (dispatcher != null)
                RetireSession();
            return;
        }
        if (dispatcher == null && !TryInitialize())
            return;
        if (avatar.ParticipantId != boundParticipant
            || !string.Equals(configuredWriterId, boundWriterId, StringComparison.Ordinal))
        {
            RetireSession();
            return;
        }
        if (NetworkUserAvatar.LocalViewTransform != boundHead)
        {
            RetireSession();
            enableHumanSnapshotProducer = false;
            Debug.LogError("[HumanSnapshot] Local HMD source changed; producer disabled.", this);
            return;
        }

        XRInputSubsystem currentInput = XRSubsystemHelpers.InputSubsystem;
        if (currentInput != xrInput)
        {
            if (xrInput != null)
                xrInput.trackingOriginUpdated -= OnTrackingOriginUpdated;
            xrInput = currentInput;
            if (xrInput != null)
                xrInput.trackingOriginUpdated += OnTrackingOriginUpdated;
            sampler.InvalidateFrameRegistration();
            hasOriginPose = false;
            Debug.LogWarning("[HumanSnapshot] XR input subsystem changed; frame_session rolled over.", this);
        }

        if (xrInput == null || !xrInput.running)
            return;
        if (!ObserveOriginChange())
        {
            RetireSession();
            return;
        }
        double now = Time.realtimeSinceStartupAsDouble;
        if (now < nextSampleTime)
            return;
        nextSampleTime = now + 1.0 / Mathf.Max(1f, publishRateHz);
        dispatcher.TryProduce(avatar.ParticipantId, out _);
    }

    /// <summary>Verification hook; attaching a sink never enables the producer.</summary>
    public void SetOfflineSink(IHumanSnapshotSink sink)
    {
        if (dispatcher != null)
            throw new InvalidOperationException("Sink cannot change within a writer session");
        offlineSink = sink;
    }

    private bool TryInitialize()
    {
        Transform localHead = NetworkUserAvatar.LocalViewTransform;
        Camera mainCamera = Camera.main; // One-time binding, never per sample.
        if (localHead == null || mainCamera == null || localHead != mainCamera.transform)
            return false;
        IHandsAggregatorSubsystem hands = XRSubsystemHelpers.HandsAggregator;
        if (hands == null || !hands.running)
            return false;
        xrOrigin = mainCamera.GetComponentInParent<XROrigin>();
        if (xrOrigin == null || xrOrigin.Origin == null
            || xrOrigin.CameraFloorOffsetObject == null)
            return false;
        xrInput = XRSubsystemHelpers.InputSubsystem;
        if (xrInput == null || !xrInput.running)
            return false;

        try
        {
            boundParticipant = avatar.ParticipantId;
            boundWriterId = configuredWriterId;
            boundHead = localHead;
            sampler = new HumanSnapshotSampler(boundParticipant, configuredWriterId,
                new QuestHumanSnapshotSource(localHead, hands), new HumanSnapshotStopwatchClock());
            dispatcher = new HumanSnapshotDispatcher(boundParticipant, sampler,
                offlineSink ?? new RosTcpHumanSnapshotSink());
        }
        catch (ArgumentException exception)
        {
            Debug.LogError("[HumanSnapshot] Configuration rejected: " + exception.Message, this);
            enableHumanSnapshotProducer = false;
            return false;
        }
        xrInput.trackingOriginUpdated += OnTrackingOriginUpdated;
        ObserveOriginChange();
        return true;
    }

    private void OnTrackingOriginUpdated(XRInputSubsystem subsystem)
    {
        if (subsystem == xrInput && sampler != null)
        {
            sampler.InvalidateFrameRegistration();
            hasOriginPose = false;
            Debug.LogWarning("[HumanSnapshot] XR tracking origin changed; frame_session rolled over.", this);
        }
    }

    private bool ObserveOriginChange()
    {
        if (xrOrigin == null || xrOrigin.Origin == null
            || xrOrigin.CameraFloorOffsetObject == null || sampler == null)
            return false;
        Transform origin = xrOrigin.Origin.transform;
        Transform offset = xrOrigin.CameraFloorOffsetObject.transform;
        Vector3 position = origin.position;
        Quaternion rotation = origin.rotation;
        Vector3 scale = origin.lossyScale;
        Vector3 offsetPosition = offset.position;
        Quaternion offsetRotation = offset.rotation;
        Vector3 offsetScale = offset.lossyScale;
        TrackingOriginModeFlags mode = xrOrigin.CurrentTrackingOriginMode;
        if (hasOriginPose && (position != lastOriginPosition
            || rotation != lastOriginRotation || scale != lastOriginScale
            || offsetPosition != lastOffsetPosition || offsetRotation != lastOffsetRotation
            || offsetScale != lastOffsetScale || mode != lastTrackingMode))
        {
            sampler.InvalidateFrameRegistration();
            Debug.LogWarning("[HumanSnapshot] XR Origin transform changed; frame_session rolled over.", this);
        }
        lastOriginPosition = position;
        lastOriginRotation = rotation;
        lastOriginScale = scale;
        lastOffsetPosition = offsetPosition;
        lastOffsetRotation = offsetRotation;
        lastOffsetScale = offsetScale;
        lastTrackingMode = mode;
        hasOriginPose = true;
        return true;
    }
}
