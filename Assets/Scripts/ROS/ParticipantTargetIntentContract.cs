using System;
using System.Diagnostics;

/// <summary>Local, transport independent representation of one explicit selection input.</summary>
public readonly struct ParticipantTargetIntentData
{
    public string ParticipantId { get; }
    public string InputWriter { get; }
    public string InputSession { get; }
    public ulong InputSequence { get; }
    public string InputClockDomain { get; }
    public ulong InputTimestampNs { get; }
    public bool Selected { get; }
    public string SourceId { get; }
    public string SessionId { get; }
    public ulong ObjectId { get; }

    public ParticipantTargetIntentData(
        string participantId, string inputWriter, string inputSession,
        ulong inputSequence, string inputClockDomain, ulong inputTimestampNs,
        bool selected, string sourceId, string sessionId, ulong objectId)
    {
        ParticipantId = participantId;
        InputWriter = inputWriter;
        InputSession = inputSession;
        InputSequence = inputSequence;
        InputClockDomain = inputClockDomain;
        InputTimestampNs = inputTimestampNs;
        Selected = selected;
        SourceId = sourceId;
        SessionId = sessionId;
        ObjectId = objectId;
    }
}

/// <summary>Pure validation and topic construction; it does not inspect Unity objects or publish.</summary>
public static class ParticipantTargetIntentBuilder
{
    private const string TopicRoot = "/share/toi/";
    private const string TopicLeaf = "/participant_target_intent";

    public static bool TryResolveTopic(
        SharedMRParticipantId participant, out string topic, out string reason)
    {
        topic = string.Empty;
        if (!PhotonSharedMRSessionSettings.TryGetRosUserId(participant, out string rosUserId))
        {
            reason = "ParticipantUnassigned";
            return false;
        }

        topic = TopicRoot + rosUserId + TopicLeaf;
        reason = "Resolved";
        return true;
    }

    public static bool MatchesParticipantTopic(string rosParticipantId, string topic)
    {
        for (int value = (int)SharedMRParticipantId.User1;
             value <= (int)SharedMRParticipantId.User3; value++)
        {
            SharedMRParticipantId participant = (SharedMRParticipantId)value;
            if (PhotonSharedMRSessionSettings.TryGetRosUserId(
                    participant, out string candidateId)
                && string.Equals(candidateId, rosParticipantId, StringComparison.Ordinal)
                && TryResolveTopic(participant, out string candidateTopic, out _))
            {
                return string.Equals(candidateTopic, topic, StringComparison.Ordinal);
            }
        }
        return false;
    }

    public static bool TryBuild(
        SharedMRParticipantId participant, string writer, string inputSession,
        ulong sequence, string clockDomain, ulong timestampNs,
        bool selected, CanonicalBottleIdentity? identity,
        out ParticipantTargetIntentData intent, out string reason)
    {
        intent = default;
        if (!PhotonSharedMRSessionSettings.TryGetRosUserId(participant, out string rosUserId))
        {
            reason = "ParticipantUnassigned";
            return false;
        }
        if (string.IsNullOrWhiteSpace(writer))
        {
            reason = "InputWriterMissing";
            return false;
        }
        if (!Guid.TryParse(inputSession, out _))
        {
            reason = "InputSessionInvalid";
            return false;
        }
        if (string.IsNullOrWhiteSpace(clockDomain))
        {
            reason = "InputClockDomainMissing";
            return false;
        }

        if (selected)
        {
            if (!identity.HasValue || !identity.Value.IsValid)
            {
                reason = "CanonicalIdentityUnavailable";
                return false;
            }
            CanonicalBottleIdentity key = identity.Value;
            intent = new ParticipantTargetIntentData(
                rosUserId, writer, inputSession, sequence, clockDomain,
                timestampNs, true, key.SourceId, key.SessionId, key.ObjectId);
        }
        else
        {
            if (identity.HasValue)
            {
                reason = "ClearMustNotCarryIdentity";
                return false;
            }
            intent = new ParticipantTargetIntentData(
                rosUserId, writer, inputSession, sequence, clockDomain,
                timestampNs, false, string.Empty, string.Empty, 0UL);
        }

        reason = "Built";
        return true;
    }
}

/// <summary>One publisher lifetime. A reconnect does not replace this session.</summary>
public sealed class ParticipantTargetIntentSession
{
    private readonly long startedAtTicks;
    private ulong nextSequence;
    private bool exhausted;
    private ulong lastTimestampNs;

    public string InputSession { get; }
    public string ClockDomain { get; }
    public ulong NextSequence => nextSequence;

    public ParticipantTargetIntentSession()
    {
        InputSession = Guid.NewGuid().ToString("D");
        ClockDomain = "unity_stopwatch/" + InputSession;
        startedAtTicks = Stopwatch.GetTimestamp();
    }

    public bool TryGetNext(out ulong sequence, out ulong timestampNs)
    {
        sequence = nextSequence;
        timestampNs = 0UL;
        if (exhausted)
        {
            return false;
        }

        long elapsedTicks = Stopwatch.GetTimestamp() - startedAtTicks;
        if (elapsedTicks < 0)
        {
            return false;
        }
        decimal elapsedNs = (decimal)elapsedTicks * 1_000_000_000m / Stopwatch.Frequency;
        if (elapsedNs > ulong.MaxValue)
        {
            return false;
        }
        timestampNs = (ulong)elapsedNs;
        if (timestampNs < lastTimestampNs)
        {
            timestampNs = lastTimestampNs;
        }
        return true;
    }

    public void RecordEmitted(ulong sequence, ulong timestampNs)
    {
        if (exhausted || sequence != nextSequence)
        {
            throw new InvalidOperationException("Intent sequence was not the next emitted sequence.");
        }
        if (timestampNs < lastTimestampNs)
        {
            throw new InvalidOperationException("Intent timestamp moved backwards.");
        }
        lastTimestampNs = timestampNs;
        if (nextSequence == ulong.MaxValue)
        {
            exhausted = true;
        }
        else
        {
            nextSequence++;
        }
    }
}
