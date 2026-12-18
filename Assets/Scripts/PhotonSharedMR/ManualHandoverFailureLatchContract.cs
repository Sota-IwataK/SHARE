using System;

/// <summary>Coordination-session failure evidence, separate from Pair hold truth.</summary>
public enum ManualHandoverFailureState
{
    Unknown = 0,
    Clear = 1,
    Latched = 2
}

public enum ManualHandoverFailureReason
{
    None = 0,
    BothHoldsLostDuringTransfer = 1,
    ReceiverHoldLostAfterRelease = 2
}

public readonly struct ManualHandoverFailureObservation
{
    public ManualHandoverSessionLifecycleState Lifecycle { get; }
    public ManualHandoverSession Session { get; }
    public TaskPhase Phase { get; }
    public SharedControlOwnerType OwnerType { get; }
    public int OwnerId { get; }
    public PairSemanticState Giver { get; }
    public PairSemanticState Receiver { get; }
    public bool HasStateAuthority { get; }
    public bool AuthorityContinuous { get; }
    public bool ParticipantsConnected { get; }
    public long NowMilliseconds { get; }
    public long SessionStartedAtMilliseconds { get; }
    public long AuthorityContinuousAfterMilliseconds { get; }
    public long MaximumEvidenceAgeMilliseconds { get; }

    public ManualHandoverFailureObservation(
        ManualHandoverSessionLifecycleState lifecycle, ManualHandoverSession session,
        TaskPhase phase, SharedControlOwnerType ownerType, int ownerId,
        PairSemanticState giver, PairSemanticState receiver,
        bool hasStateAuthority, bool authorityContinuous, bool participantsConnected,
        long nowMilliseconds, long sessionStartedAtMilliseconds,
        long authorityContinuousAfterMilliseconds, long maximumEvidenceAgeMilliseconds)
    {
        Lifecycle = lifecycle;
        Session = session;
        Phase = phase;
        OwnerType = ownerType;
        OwnerId = ownerId;
        Giver = giver;
        Receiver = receiver;
        HasStateAuthority = hasStateAuthority;
        AuthorityContinuous = authorityContinuous;
        ParticipantsConnected = participantsConnected;
        NowMilliseconds = nowMilliseconds;
        SessionStartedAtMilliseconds = sessionStartedAtMilliseconds;
        AuthorityContinuousAfterMilliseconds = authorityContinuousAfterMilliseconds;
        MaximumEvidenceAgeMilliseconds = maximumEvidenceAgeMilliseconds;
    }
}

/// <summary>Pure session-level latch. Unavailable observations never become physical failure.</summary>
public static class ManualHandoverFailureLatchContract
{
    public static ManualHandoverFailureState BeginSession(
        ManualHandoverSessionLifecycleState lifecycle, ManualHandoverSession session)
        => lifecycle == ManualHandoverSessionLifecycleState.Active && session.IsValid
            ? ManualHandoverFailureState.Clear : ManualHandoverFailureState.Unknown;

    public static ManualHandoverFailureState Advance(
        ManualHandoverFailureState current, ManualHandoverFailureObservation observation,
        out ManualHandoverFailureReason reason)
    {
        reason = ManualHandoverFailureReason.None;
        if (current == ManualHandoverFailureState.Latched)
            return ManualHandoverFailureState.Latched;
        if (current != ManualHandoverFailureState.Clear)
            return ManualHandoverFailureState.Unknown;
        if (observation.Lifecycle != ManualHandoverSessionLifecycleState.Active
            || !observation.Session.IsValid || !observation.HasStateAuthority
            || !observation.AuthorityContinuous || !observation.ParticipantsConnected)
            return current;

        bool receiverFresh = Fresh(observation.Receiver,
            observation.Session.RoleBinding.ReceiverParticipantId,
            observation.Session.TargetBottleKey, observation);
        if (observation.Phase == TaskPhase.Transfer
            && observation.OwnerType == SharedControlOwnerType.Robot
            && observation.OwnerId == observation.Session.RoleBinding.GiverRobotId
            && Fresh(observation.Giver,
                observation.Session.RoleBinding.GiverParticipantId,
                observation.Session.TargetBottleKey, observation)
            && receiverFresh
            && !observation.Giver.holds_object && !observation.Receiver.holds_object)
            reason = ManualHandoverFailureReason.BothHoldsLostDuringTransfer;
        else if (observation.Phase == TaskPhase.Released
            && observation.OwnerType == SharedControlOwnerType.Robot
            && observation.OwnerId == observation.Session.RoleBinding.ReceiverRobotId
            && receiverFresh && !observation.Receiver.holds_object)
            reason = ManualHandoverFailureReason.ReceiverHoldLostAfterRelease;
        return reason == ManualHandoverFailureReason.None
            ? current : ManualHandoverFailureState.Latched;
    }

    private static bool Fresh(PairSemanticState pair, SharedMRParticipantId expectedParticipant,
        CanonicalBottleIdentity target, ManualHandoverFailureObservation observation)
    {
        return pair.participant_id == expectedParticipant
            && pair.valid && !pair.stale
            && !string.IsNullOrWhiteSpace(pair.session_id)
            && pair.canonical_held_key.HasValue
            && pair.canonical_held_key.Value == target
            && observation.MaximumEvidenceAgeMilliseconds > 0
            && observation.NowMilliseconds >= pair.receive_time
            && pair.receive_time > observation.SessionStartedAtMilliseconds
            && pair.receive_time > observation.AuthorityContinuousAfterMilliseconds
            && observation.NowMilliseconds - pair.receive_time
                <= observation.MaximumEvidenceAgeMilliseconds;
    }
}
