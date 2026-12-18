using UnityEngine;

/// <summary>
/// Explicit selection entry point. No scene event or ROS transport is attached by default.
/// </summary>
[DisallowMultipleComponent]
public sealed class ParticipantTargetIntentPublisher : MonoBehaviour
{
    [SerializeField] private bool enableParticipantTargetIntentPublisher = false;
    [SerializeField] private string configuredInputWriterId = string.Empty;
    [SerializeField] private bool logDiagnostics = true;

    private ParticipantTargetIntentSession session;
    private IParticipantTargetIntentSink sink;
    private static ParticipantTargetIntentPublisher activePublisher;

    public bool PublisherEnabled => enableParticipantTargetIntentPublisher;
    public string InputSession => session != null ? session.InputSession : string.Empty;
    public ulong NextSequence => session != null ? session.NextSequence : 0UL;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        activePublisher = null;
    }

    private void Awake()
    {
        session = new ParticipantTargetIntentSession();
        if (activePublisher != null && activePublisher != this)
        {
            enabled = false;
            Debug.LogError("[ParticipantTargetIntent] Duplicate publisher component disabled.", this);
            return;
        }
        activePublisher = this;
    }

    private void OnDestroy()
    {
        if (activePublisher == this)
        {
            activePublisher = null;
        }
    }

    /// <summary>Offline verification hook. Does not register a production ROS publisher.</summary>
    public void SetOfflineSink(IParticipantTargetIntentSink offlineSink)
    {
        sink = offlineSink;
    }

    public bool TrySelect(NetworkedSharedSceneObject selectedBottle, out string reason)
    {
        if (!TryPrepare(out SharedMRParticipantId participant, out reason))
        {
            LogAttempt("Select", selectedBottle, participant, default, false, reason);
            return false;
        }

        var dispatcher = new ParticipantTargetIntentDispatcher(
            participant, configuredInputWriterId, session, sink);
        bool emitted = dispatcher.TrySelect(
            selectedBottle, out ParticipantTargetIntentData intent, out reason);
        LogAttempt("Select", selectedBottle, participant, intent, emitted, reason);
        return emitted;
    }

    public bool TryClear(out string reason)
    {
        if (!TryPrepare(out SharedMRParticipantId participant, out reason))
        {
            LogAttempt("Clear", null, participant, default, false, reason);
            return false;
        }

        var dispatcher = new ParticipantTargetIntentDispatcher(
            participant, configuredInputWriterId, session, sink);
        bool emitted = dispatcher.TryClear(out ParticipantTargetIntentData intent, out reason);
        LogAttempt("Clear", null, participant, intent, emitted, reason);
        return emitted;
    }

    private bool TryPrepare(
        out SharedMRParticipantId participant, out string reason)
    {
        participant = SharedMRParticipantId.Unassigned;
        if (!enableParticipantTargetIntentPublisher)
        {
            reason = "PublisherDisabled";
            return false;
        }
        if (activePublisher != this)
        {
            reason = "DuplicatePublisher";
            return false;
        }
        if (session == null)
        {
            reason = "PublisherSessionUnavailable";
            return false;
        }
        NetworkUserAvatar avatar = NetworkUserAvatar.Local;
        if (avatar == null || !avatar.IsLocalUser || !avatar.IsNetworkStateReady)
        {
            reason = "LocalParticipantUnavailable";
            return false;
        }
        participant = avatar.ParticipantId;
        if (!PhotonSharedMRSessionSettings.TryGetRosUserId(participant, out _)
            || avatar.IsPcObserverAvatar
            || avatar.RobotTarget == SharedMRRobotTarget.Observer
            || avatar.CurrentRole == SharedUserRole.Supervisor)
        {
            reason = "ParticipantNotEligible";
            return false;
        }
        if (sink == null)
        {
            if (!Application.isPlaying)
            {
                reason = "PublisherTransportUnavailable";
                return false;
            }
            sink = new RosTcpParticipantTargetIntentSink();
        }
        reason = "Ready";
        return true;
    }

    private void LogAttempt(
        string eventName, NetworkedSharedSceneObject selectedBottle,
        SharedMRParticipantId participant, ParticipantTargetIntentData intent,
        bool emitted, string reason)
    {
        if (!logDiagnostics)
        {
            return;
        }
        string selectedObjectDiagnostic = selectedBottle != null
            ? selectedBottle.name + "#" + UnityObjectIdentity.DiagnosticId(selectedBottle.gameObject)
            : "<none>";
        bool hasAttemptedIntent = !string.IsNullOrEmpty(intent.InputSession);
        string identity = hasAttemptedIntent && intent.Selected
            ? "(" + intent.SourceId + "," + intent.SessionId + "," + intent.ObjectId + ")"
            : "unavailable";
        string timestamp = hasAttemptedIntent
            ? intent.InputTimestampNs.ToString()
            : session != null && session.TryGetNext(out _, out ulong diagnosticTime)
                ? diagnosticTime.ToString()
                : "unavailable";
        Debug.Log(
            "[ParticipantTargetIntent] event=" + eventName
            + " participant=" + participant
            + " inputWriter=" + configuredInputWriterId
            + " inputSession=" + InputSession
            + " inputSequence=" + (hasAttemptedIntent ? intent.InputSequence.ToString() : NextSequence.ToString())
            + " selectedObject=" + selectedObjectDiagnostic
            + " canonicalKey=" + identity
            + " clockDomain=" + (hasAttemptedIntent ? intent.InputClockDomain : session != null ? session.ClockDomain : "<none>")
            + " timestampNs=" + timestamp
            + " emitted=" + emitted
            + " reason=" + reason,
            this);
    }
}
