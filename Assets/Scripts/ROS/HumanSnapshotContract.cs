using System;
using System.Diagnostics;
using UnityEngine;

/// <summary>One local-Quest-world observation. This type does not encode a ROS or shared-world transform.</summary>
public readonly struct HumanSnapshotData
{
    public readonly string ParticipantId;
    public readonly string WriterId;
    public readonly string WriterSession;
    public readonly ulong Sequence;
    public readonly string ClockDomain;
    public readonly ulong SourceTimestampNs;
    public readonly string FrameId;
    public readonly string FrameSession;
    public readonly bool SnapshotValid;
    public readonly Vector3 HeadPosition;
    public readonly Vector3 HeadForward;
    public readonly Vector3 MiddleProximalPosition;
    public readonly Vector3 ThumbTipPosition;
    public readonly Vector3 IndexTipPosition;

    public HumanSnapshotData(string participantId, string writerId, string writerSession,
        ulong sequence, string clockDomain, ulong sourceTimestampNs, string frameId,
        string frameSession, Vector3 headPosition, Vector3 headForward,
        Vector3 middleProximalPosition, Vector3 thumbTipPosition, Vector3 indexTipPosition)
    {
        ParticipantId = participantId;
        WriterId = writerId;
        WriterSession = writerSession;
        Sequence = sequence;
        ClockDomain = clockDomain;
        SourceTimestampNs = sourceTimestampNs;
        FrameId = frameId;
        FrameSession = frameSession;
        SnapshotValid = true;
        HeadPosition = headPosition;
        HeadForward = headForward;
        MiddleProximalPosition = middleProximalPosition;
        ThumbTipPosition = thumbTipPosition;
        IndexTipPosition = indexTipPosition;
    }
}

public interface IHumanSnapshotSource
{
    bool TryGetHead(out Vector3 position, out Vector3 forward);
    bool TryGetMiddleProximal(out Vector3 position);
    bool TryGetThumbTip(out Vector3 position);
    bool TryGetIndexTip(out Vector3 position);
}

public interface IHumanSnapshotClock
{
    bool TryGetTimestampNs(out ulong timestampNs);
}

/// <summary>Elapsed nanoseconds since this clock instance was constructed, never a sensor or wall timestamp.</summary>
public sealed class HumanSnapshotStopwatchClock : IHumanSnapshotClock
{
    private readonly long startTicks;

    public HumanSnapshotStopwatchClock()
    {
        startTicks = Stopwatch.GetTimestamp();
    }

    public bool TryGetTimestampNs(out ulong timestampNs)
    {
        timestampNs = 0UL;
        if (!Stopwatch.IsHighResolution || Stopwatch.Frequency <= 0)
            return false;

        long elapsedTicks = Stopwatch.GetTimestamp() - startTicks;
        return TryConvertTicks(elapsedTicks, Stopwatch.Frequency, out timestampNs);
    }

    public static bool TryConvertTicks(long elapsedTicks, long frequency, out ulong timestampNs)
    {
        timestampNs = 0UL;
        if (elapsedTicks < 0 || frequency <= 0)
            return false;

        // decimal avoids float precision loss and overflow in an integer ticks * 1e9 expression.
        decimal nanoseconds = (decimal)elapsedTicks * 1000000000m / frequency;
        if (nanoseconds < 0m || nanoseconds > ulong.MaxValue)
            return false;
        timestampNs = (ulong)nanoseconds;
        return true;
    }
}

/// <summary>Pure sampling, validation, participant, sequence and frame-session contract.</summary>
public sealed class HumanSnapshotSampler
{
    private readonly IHumanSnapshotSource source;
    private readonly IHumanSnapshotClock clock;
    private readonly string participantId;
    private readonly string writerId;
    private readonly string writerSession;
    private readonly string clockDomain;
    private readonly string frameId;
    private string frameSession;
    private ulong nextSequence = 1UL;
    private ulong lastTimestampNs;
    private bool hasTimestamp;
    private bool exhausted;

    public ulong NextSequence => nextSequence;
    public string WriterSession => writerSession;
    public string FrameSession => frameSession;
    public string FrameId => frameId;

    public HumanSnapshotSampler(SharedMRParticipantId participant, string writerId,
        IHumanSnapshotSource source, IHumanSnapshotClock clock)
    {
        if (participant != SharedMRParticipantId.User1 && participant != SharedMRParticipantId.User2)
            throw new ArgumentException("Paper 1 requires User1 or User2", nameof(participant));
        if (!IsSafeWriterId(writerId))
            throw new ArgumentException("Writer ID must be a nonempty stable token", nameof(writerId));
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        PhotonSharedMRSessionSettings.TryGetRosUserId(participant, out participantId);
        this.writerId = writerId;
        writerSession = Guid.NewGuid().ToString("D");
        frameSession = Guid.NewGuid().ToString("D");
        clockDomain = "unity_stopwatch/" + writerSession;
        frameId = "unity_world_local/" + writerId;
    }

    private static bool IsSafeWriterId(string value)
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

    public void InvalidateFrameRegistration()
    {
        frameSession = Guid.NewGuid().ToString("D");
    }

    public bool TrySample(SharedMRParticipantId currentParticipant,
        out HumanSnapshotData snapshot, out string reason)
    {
        snapshot = default;
        if ((currentParticipant != SharedMRParticipantId.User1
            && currentParticipant != SharedMRParticipantId.User2)
            || !PhotonSharedMRSessionSettings.TryGetRosUserId(currentParticipant, out string currentId)
            || !string.Equals(currentId, participantId, StringComparison.Ordinal))
        {
            reason = "ParticipantMismatch";
            return false;
        }
        if (exhausted)
        {
            reason = "SequenceExhausted";
            return false;
        }

        // Count every sampling attempt, including failed tracking and failed clock reads.
        ulong sequence = nextSequence;
        if (nextSequence == ulong.MaxValue)
            exhausted = true;
        else
            nextSequence++;

        // This is the start of the producer observation, not a sensor capture time.
        bool clockValid = clock.TryGetTimestampNs(out ulong timestampNs);
        bool headValid = source.TryGetHead(out Vector3 head, out Vector3 forward);
        bool middleValid = source.TryGetMiddleProximal(out Vector3 middle);
        bool thumbValid = source.TryGetThumbTip(out Vector3 thumb);
        bool indexValid = source.TryGetIndexTip(out Vector3 index);

        if (!clockValid || (hasTimestamp && timestampNs <= lastTimestampNs))
        {
            reason = !clockValid ? "ClockUnavailable" : "TimestampNotIncreasing";
            return false;
        }
        hasTimestamp = true;
        lastTimestampNs = timestampNs;

        if (!headValid || !middleValid || !thumbValid || !indexValid)
        {
            reason = "TrackingInvalid";
            return false;
        }
        if (!IsFinite(head) || !IsFinite(middle) || !IsFinite(thumb)
            || !IsFinite(index) || !IsFinite(forward))
        {
            reason = "NonFinitePose";
            return false;
        }
        float forwardSqr = forward.sqrMagnitude;
        if (forwardSqr < 1e-12f || float.IsNaN(forwardSqr) || float.IsInfinity(forwardSqr))
        {
            reason = "HeadForwardInvalid";
            return false;
        }
        forward /= Mathf.Sqrt(forwardSqr);
        snapshot = new HumanSnapshotData(participantId, writerId, writerSession, sequence,
            clockDomain, timestampNs, frameId, frameSession,
            head, forward, middle, thumb, index);
        reason = "Valid";
        return true;
    }

    private static bool IsFinite(Vector3 value)
    {
        return !float.IsNaN(value.x) && !float.IsInfinity(value.x)
            && !float.IsNaN(value.y) && !float.IsInfinity(value.y)
            && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
    }
}
