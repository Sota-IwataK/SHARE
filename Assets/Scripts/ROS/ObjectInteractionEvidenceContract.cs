using System;
using System.Diagnostics;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;

public enum ObjectInteractionTruth : byte
{
    Unknown = 0,
    False = 1,
    True = 2
}

public enum ObjectInteractionSource : byte
{
    MrtkSelection = 1
}

/// <summary>One Quest observation of selection, never physical contact or target intent.</summary>
public readonly struct ObjectInteractionEvidenceData
{
    public readonly string ParticipantId;
    public readonly string WriterId;
    public readonly string WriterSession;
    public readonly ulong Sequence;
    public readonly string ClockDomain;
    public readonly ulong SourceTimestampNs;
    public readonly CanonicalBottleIdentity Identity;
    public readonly ObjectInteractionTruth State;
    public readonly ObjectInteractionSource Source;

    public ObjectInteractionEvidenceData(string participantId, string writerId,
        string writerSession, ulong sequence, string clockDomain, ulong sourceTimestampNs,
        CanonicalBottleIdentity identity, ObjectInteractionTruth state,
        ObjectInteractionSource source)
    {
        ParticipantId = participantId;
        WriterId = writerId;
        WriterSession = writerSession;
        Sequence = sequence;
        ClockDomain = clockDomain;
        SourceTimestampNs = sourceTimestampNs;
        Identity = identity;
        State = state;
        Source = source;
    }
}

public static class ObjectInteractionEvidenceContract
{
    public static bool CanPublish(bool localInputAuthority, bool networkReady,
        SharedMRParticipantId participant, ShareDeviceType deviceType,
        SharedUserRole role, SharedMRRobotTarget robotTarget)
    {
        return HumanSnapshotAuthority.CanPublish(localInputAuthority, networkReady,
            participant, deviceType, role, robotTarget);
    }

    public static bool TryTopic(SharedMRParticipantId participant, out string topic)
    {
        if ((participant == SharedMRParticipantId.User1 || participant == SharedMRParticipantId.User2)
            && PhotonSharedMRSessionSettings.TryGetRosUserId(participant, out string rosId))
        {
            topic = "/share/users/" + rosId + "/bottle_interaction_evidence";
            return true;
        }
        topic = null;
        return false;
    }

    public static bool MatchesTopic(string participantId, string topic)
    {
        return (participantId == "user_1"
                && topic == "/share/users/user_1/bottle_interaction_evidence")
            || (participantId == "user_2"
                && topic == "/share/users/user_2/bottle_interaction_evidence");
    }

    /// <summary>Only an interactor below the same local XR Origin as the local HMD is admitted.</summary>
    public static bool IsLocalInteractorTransform(Transform interactor,
        Transform localHead, XROrigin localOrigin)
    {
        return interactor != null && localHead != null && localOrigin != null
            && localOrigin.Origin != null
            && localHead.IsChildOf(localOrigin.Origin.transform)
            && interactor.IsChildOf(localOrigin.Origin.transform)
            && interactor.GetComponentInParent<XROrigin>() == localOrigin;
    }

    public static bool IsValid(ObjectInteractionEvidenceData evidence, string topic)
    {
        return MatchesTopic(evidence.ParticipantId, topic)
            && IsSafeWriterId(evidence.WriterId)
            && Guid.TryParse(evidence.WriterSession, out _)
            && evidence.Sequence > 0UL
            && evidence.ClockDomain == "unity_stopwatch/" + evidence.WriterSession
            && evidence.Identity.IsValid
            && (evidence.State == ObjectInteractionTruth.Unknown
                || evidence.State == ObjectInteractionTruth.False
                || evidence.State == ObjectInteractionTruth.True)
            && evidence.Source == ObjectInteractionSource.MrtkSelection;
    }

    public static bool IsSafeWriterId(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64)
            return false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                return false;
        }
        return true;
    }
}

public interface IObjectInteractionClock
{
    bool TryGetTimestampNs(out ulong timestampNs);
}

/// <summary>Operational send schedule; invalid intervals never produce periodic attempts.</summary>
public sealed class ObjectInteractionHeartbeatSchedule
{
    public const float MinimumIntervalSeconds = 0.25f;
    private double nextAt = double.PositiveInfinity;
    private float scheduledInterval;
    public double NextAt => nextAt;

    public static bool IsValidInterval(float interval)
    {
        return interval >= MinimumIntervalSeconds
            && !float.IsNaN(interval) && !float.IsInfinity(interval);
    }

    public void Reset(double now, float interval)
    {
        scheduledInterval = interval;
        nextAt = IsValidInterval(interval) ? now + interval : double.PositiveInfinity;
    }

    public bool TryConsumeDue(double now, float interval, bool hasActiveSelection)
    {
        if (!hasActiveSelection || !IsValidInterval(interval))
        {
            nextAt = double.PositiveInfinity;
            return false;
        }
        if (double.IsPositiveInfinity(nextAt) || interval != scheduledInterval)
        {
            Reset(now, interval);
            return false;
        }
        if (now < nextAt)
            return false;
        nextAt = now + interval; // No catch-up loop after a paused frame.
        return true;
    }
}

/// <summary>Pure per-Bottle selection lifecycle; only the last local exit is FALSE.</summary>
public sealed class ObjectInteractionSelectionState
{
    private readonly HashSet<object> selectors = new HashSet<object>();
    public int Count => selectors.Count;
    public IEnumerable<object> Selectors => selectors;

    public bool Enter(object interactor)
    {
        if (interactor == null)
            return false;
        int before = selectors.Count;
        return selectors.Add(interactor) && before == 0;
    }

    public ObjectInteractionTruth? Exit(object interactor)
    {
        if (interactor == null || !selectors.Remove(interactor))
            return ObjectInteractionTruth.Unknown;
        return selectors.Count == 0 ? ObjectInteractionTruth.False : (ObjectInteractionTruth?)null;
    }

    public bool Invalidate()
    {
        bool wasActive = selectors.Count > 0;
        selectors.Clear();
        return wasActive;
    }
}

/// <summary>Quest application monotonic time since writer startup, not sensor or ROS time.</summary>
public sealed class ObjectInteractionStopwatchClock : IObjectInteractionClock
{
    private readonly long startTicks = Stopwatch.GetTimestamp();

    public bool TryGetTimestampNs(out ulong timestampNs)
    {
        return HumanSnapshotStopwatchClock.TryConvertTicks(
            Stopwatch.GetTimestamp() - startTicks, Stopwatch.Frequency, out timestampNs);
    }
}

/// <summary>Consumes sequence on every deduplicated event, invalidation or heartbeat attempt.</summary>
public sealed class ObjectInteractionWriterSession
{
    private readonly IObjectInteractionClock clock;
    private ulong nextSequence = 1UL;
    private ulong lastTimestampNs;
    private bool hasTimestamp;
    private bool exhausted;

    public string ParticipantId { get; }
    public string WriterId { get; }
    public string WriterSession { get; }
    public string ClockDomain { get; }
    public ulong NextSequence => exhausted ? 0UL : nextSequence;

    public ObjectInteractionWriterSession(SharedMRParticipantId participant,
        string writerId, IObjectInteractionClock clock)
    {
        if (!ObjectInteractionEvidenceContract.TryTopic(participant, out _))
            throw new ArgumentException("User1 or User2 is required", nameof(participant));
        if (!ObjectInteractionEvidenceContract.IsSafeWriterId(writerId))
            throw new ArgumentException("Stable writer ID is required", nameof(writerId));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        PhotonSharedMRSessionSettings.TryGetRosUserId(participant, out string rosId);
        ParticipantId = rosId;
        WriterId = writerId;
        WriterSession = Guid.NewGuid().ToString("D");
        ClockDomain = "unity_stopwatch/" + WriterSession;
    }

    public bool TryConsume(out ulong sequence, out ulong timestampNs)
    {
        sequence = 0UL;
        timestampNs = 0UL;
        if (exhausted)
            return false;
        sequence = nextSequence;
        if (nextSequence == ulong.MaxValue)
            exhausted = true;
        else
            nextSequence++;
        if (!clock.TryGetTimestampNs(out timestampNs))
            return false;
        if (hasTimestamp && timestampNs < lastTimestampNs)
            return false;
        if (hasTimestamp && timestampNs == lastTimestampNs)
        {
            if (lastTimestampNs == ulong.MaxValue)
                return false;
            timestampNs = lastTimestampNs + 1UL;
        }
        lastTimestampNs = timestampNs;
        hasTimestamp = true;
        return true;
    }
}

public interface IObjectInteractionEvidenceSink
{
    bool TryEmit(string topic, ObjectInteractionEvidenceData evidence, out string reason);
}

public sealed class ObjectInteractionEvidenceDispatcher
{
    private readonly ObjectInteractionWriterSession session;
    private readonly IObjectInteractionEvidenceSink sink;
    private readonly string topic;

    public ObjectInteractionEvidenceDispatcher(SharedMRParticipantId participant,
        ObjectInteractionWriterSession session, IObjectInteractionEvidenceSink sink)
    {
        if (!ObjectInteractionEvidenceContract.TryTopic(participant, out topic))
            throw new ArgumentException("Participant topic unavailable", nameof(participant));
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.sink = sink ?? throw new ArgumentNullException(nameof(sink));
        if (!ObjectInteractionEvidenceContract.MatchesTopic(session.ParticipantId, topic))
            throw new ArgumentException("Writer participant mismatch", nameof(session));
    }

    public bool TryEmit(CanonicalBottleIdentity identity, ObjectInteractionTruth state,
        out ObjectInteractionEvidenceData attempted, out string reason)
    {
        attempted = default;
        if (!identity.IsValid || (state != ObjectInteractionTruth.Unknown
            && state != ObjectInteractionTruth.False && state != ObjectInteractionTruth.True))
        {
            reason = "InvalidRelation";
            return false;
        }
        if (!session.TryConsume(out ulong sequence, out ulong timestampNs))
        {
            reason = "WriterClockOrSequenceUnavailable";
            return false;
        }
        attempted = new ObjectInteractionEvidenceData(session.ParticipantId, session.WriterId,
            session.WriterSession, sequence, session.ClockDomain, timestampNs,
            identity, state, ObjectInteractionSource.MrtkSelection);
        if (!ObjectInteractionEvidenceContract.IsValid(attempted, topic))
        {
            reason = "EvidenceInvalid";
            return false;
        }
        return sink.TryEmit(topic, attempted, out reason);
    }
}
