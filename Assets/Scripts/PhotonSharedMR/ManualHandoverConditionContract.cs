using System;

/// <summary>Evidence truth. Unknown is never persisted as a negative observation.</summary>
public enum ManualHandoverConditionTruth
{
    Unknown = 0,
    False = 1,
    True = 2
}

/// <summary>Proposed semantic event, separate from transport-event diagnostics.</summary>
public enum ManualHandoverSemanticEventType
{
    TransferConfirmed = 0,
    ReleaseConfirmed = 1,
    CompletionConfirmed = 2
}

/// <summary>One authority-accepted hold observation, with a full canonical key even when hold is false.</summary>
public readonly struct ManualHandoverHoldEvidence
{
    public ManualHandoverConditionTruth Hold { get; }
    public CanonicalBottleIdentity? ObjectKey { get; }
    public bool IsFresh { get; }
    public bool IsAuthorityAccepted { get; }

    public ManualHandoverHoldEvidence(
        ManualHandoverConditionTruth hold,
        CanonicalBottleIdentity? objectKey,
        bool isFresh,
        bool isAuthorityAccepted)
    {
        Hold = hold;
        ObjectKey = objectKey;
        IsFresh = isFresh;
        IsAuthorityAccepted = isAuthorityAccepted;
    }
}

/// <summary>Immutable inputs supplied by the authority-side semantic adapter, not by the predicate.</summary>
public readonly struct ManualHandoverConditionSnapshot
{
    public TaskPhase CurrentPhase { get; }
    public ManualHandoverSessionLifecycleState LifecycleState { get; }
    public ManualHandoverSession Session { get; }
    public string ObservedCoordinationSessionId { get; }
    public bool? HasStateAuthority { get; }
    public ManualHandoverHoldEvidence Giver { get; }
    public ManualHandoverHoldEvidence Receiver { get; }
    public bool OwnerAvailable { get; }
    public SharedControlOwnerType OwnerType { get; }
    public int OwnerId { get; }
    public ManualHandoverConditionTruth FailureLatched { get; }

    public ManualHandoverConditionSnapshot(
        TaskPhase currentPhase,
        ManualHandoverSessionLifecycleState lifecycleState,
        ManualHandoverSession session,
        string observedCoordinationSessionId,
        bool? hasStateAuthority,
        ManualHandoverHoldEvidence giver,
        ManualHandoverHoldEvidence receiver,
        bool ownerAvailable,
        SharedControlOwnerType ownerType,
        int ownerId,
        ManualHandoverConditionTruth failureLatched)
    {
        CurrentPhase = currentPhase;
        LifecycleState = lifecycleState;
        Session = session;
        ObservedCoordinationSessionId = observedCoordinationSessionId;
        HasStateAuthority = hasStateAuthority;
        Giver = giver;
        Receiver = receiver;
        OwnerAvailable = ownerAvailable;
        OwnerType = ownerType;
        OwnerId = ownerId;
        FailureLatched = failureLatched;
    }
}

public readonly struct ManualHandoverConditionResult
{
    public ManualHandoverConditionTruth Truth { get; }
    public ManualHandoverValidationResult Reason { get; }
    public bool AllowsForwardTransition => Truth == ManualHandoverConditionTruth.True;

    public ManualHandoverConditionResult(
        ManualHandoverConditionTruth truth,
        ManualHandoverValidationResult reason)
    {
        Truth = truth;
        Reason = reason;
    }
}

/// <summary>A pure proposed control-state change. Applying it is a separate authority operation.</summary>
public readonly struct ManualHandoverControlCommitPlan
{
    public ManualHandoverSemanticEventType EventType { get; }
    public string CoordinationSessionId { get; }
    public CanonicalBottleIdentity TargetBottleKey { get; }
    public TaskPhase CurrentPhase { get; }
    public TaskPhase NextPhase { get; }
    public SharedControlOwnerType CurrentOwnerType { get; }
    public int CurrentOwnerId { get; }
    public SharedControlOwnerType NextOwnerType { get; }
    public int NextOwnerId { get; }

    public ManualHandoverControlCommitPlan(
        ManualHandoverSemanticEventType eventType,
        string coordinationSessionId,
        CanonicalBottleIdentity targetBottleKey,
        TaskPhase currentPhase,
        TaskPhase nextPhase,
        SharedControlOwnerType currentOwnerType,
        int currentOwnerId,
        SharedControlOwnerType nextOwnerType,
        int nextOwnerId)
    {
        EventType = eventType;
        CoordinationSessionId = coordinationSessionId;
        TargetBottleKey = targetBottleKey;
        CurrentPhase = currentPhase;
        NextPhase = nextPhase;
        CurrentOwnerType = currentOwnerType;
        CurrentOwnerId = currentOwnerId;
        NextOwnerType = nextOwnerType;
        NextOwnerId = nextOwnerId;
    }
}

/// <summary>Pure continuity record; a caller must supply monotonic authority time and persist it safely.</summary>
public readonly struct ManualHandoverCompletionRun
{
    public bool IsTracking { get; }
    public string CoordinationSessionId { get; }
    public CanonicalBottleIdentity TargetBottleKey { get; }
    public long StartedAtMilliseconds { get; }
    public long LastSampleAtMilliseconds { get; }

    public ManualHandoverCompletionRun(
        string coordinationSessionId,
        CanonicalBottleIdentity targetBottleKey,
        long startedAtMilliseconds,
        long lastSampleAtMilliseconds)
    {
        IsTracking = true;
        CoordinationSessionId = coordinationSessionId;
        TargetBottleKey = targetBottleKey;
        StartedAtMilliseconds = startedAtMilliseconds;
        LastSampleAtMilliseconds = lastSampleAtMilliseconds;
    }
}

/// <summary>Pure manual-handover predicates. No FSM, Photon, ROS, ownership or lifecycle mutation.</summary>
public static class ManualHandoverConditionContract
{
    private static ManualHandoverConditionResult True() =>
        new ManualHandoverConditionResult(
            ManualHandoverConditionTruth.True, ManualHandoverValidationResult.Accepted);

    private static ManualHandoverConditionResult False(ManualHandoverValidationResult reason) =>
        new ManualHandoverConditionResult(ManualHandoverConditionTruth.False, reason);

    private static ManualHandoverConditionResult Unknown(ManualHandoverValidationResult reason) =>
        new ManualHandoverConditionResult(ManualHandoverConditionTruth.Unknown, reason);

    public static ManualHandoverConditionResult EvaluateTransfer(
        ManualHandoverConditionSnapshot snapshot)
    {
        ManualHandoverConditionResult common = ValidateCommon(snapshot, TaskPhase.Ready);
        if (!common.AllowsForwardTransition) return common;
        ManualHandoverConditionResult owner = ValidateOwner(
            snapshot, snapshot.Session.RoleBinding.GiverRobotId);
        if (!owner.AllowsForwardTransition) return owner;
        if (snapshot.Giver.Hold == ManualHandoverConditionTruth.False)
            return False(ManualHandoverValidationResult.GiverNotHolding);
        if (snapshot.Receiver.Hold == ManualHandoverConditionTruth.False)
            return False(ManualHandoverValidationResult.ReceiverNotHolding);
        return True();
    }

    public static ManualHandoverConditionResult EvaluateRelease(
        ManualHandoverConditionSnapshot snapshot)
    {
        ManualHandoverConditionResult common = ValidateCommon(snapshot, TaskPhase.Transfer);
        if (!common.AllowsForwardTransition) return common;
        ManualHandoverConditionResult owner = ValidateOwner(
            snapshot, snapshot.Session.RoleBinding.GiverRobotId);
        if (!owner.AllowsForwardTransition) return owner;
        if (snapshot.Receiver.Hold == ManualHandoverConditionTruth.False)
            return False(ManualHandoverValidationResult.ReceiverLostHold);
        if (snapshot.Giver.Hold == ManualHandoverConditionTruth.True)
            return False(ManualHandoverValidationResult.GiverStillHolding);
        return True();
    }

    public static ManualHandoverConditionResult EvaluateCompletion(
        ManualHandoverConditionSnapshot snapshot,
        ManualHandoverCompletionRun run,
        long nowMilliseconds,
        long requiredWindowMilliseconds)
    {
        ManualHandoverConditionResult baseResult = ValidateCompletionBase(snapshot);
        if (!baseResult.AllowsForwardTransition) return baseResult;
        if (requiredWindowMilliseconds <= 0 || nowMilliseconds < 0)
            return Unknown(ManualHandoverValidationResult.EvidenceMissing);
        if (!run.IsTracking
            || !string.Equals(run.CoordinationSessionId,
                snapshot.Session.CoordinationSessionId, StringComparison.Ordinal)
            || run.TargetBottleKey != snapshot.Session.TargetBottleKey
            || run.StartedAtMilliseconds < 0
            || run.LastSampleAtMilliseconds != nowMilliseconds
            || nowMilliseconds < run.StartedAtMilliseconds)
            return Unknown(ManualHandoverValidationResult.EvidenceMissing);
        return nowMilliseconds - run.StartedAtMilliseconds >= requiredWindowMilliseconds
            ? True()
            : False(ManualHandoverValidationResult.StabilityWindowNotMet);
    }

    /// <summary>Resets on false/unknown, session change, time rollback or an injected maximum sample gap.</summary>
    public static ManualHandoverCompletionRun AdvanceCompletionRun(
        ManualHandoverCompletionRun previous,
        ManualHandoverConditionSnapshot snapshot,
        long nowMilliseconds,
        long maximumSampleGapMilliseconds)
    {
        if (nowMilliseconds < 0 || maximumSampleGapMilliseconds <= 0
            || !ValidateCompletionBase(snapshot).AllowsForwardTransition)
            return default;

        bool continuous = previous.IsTracking
            && string.Equals(previous.CoordinationSessionId,
                snapshot.Session.CoordinationSessionId, StringComparison.Ordinal)
            && previous.TargetBottleKey == snapshot.Session.TargetBottleKey
            && nowMilliseconds >= previous.LastSampleAtMilliseconds
            && nowMilliseconds - previous.LastSampleAtMilliseconds <= maximumSampleGapMilliseconds;
        long startedAt = continuous ? previous.StartedAtMilliseconds : nowMilliseconds;
        return new ManualHandoverCompletionRun(
            snapshot.Session.CoordinationSessionId,
            snapshot.Session.TargetBottleKey,
            startedAt,
            nowMilliseconds);
    }

    public static bool TryPlanTransfer(
        ManualHandoverConditionSnapshot snapshot,
        out ManualHandoverControlCommitPlan plan,
        out ManualHandoverConditionResult result)
    {
        result = EvaluateTransfer(snapshot);
        plan = default;
        if (!result.AllowsForwardTransition) return false;
        plan = Plan(snapshot, ManualHandoverSemanticEventType.TransferConfirmed,
            TaskPhase.Transfer, snapshot.Session.RoleBinding.GiverRobotId);
        return true;
    }

    public static bool TryPlanRelease(
        ManualHandoverConditionSnapshot snapshot,
        out ManualHandoverControlCommitPlan plan,
        out ManualHandoverConditionResult result)
    {
        result = EvaluateRelease(snapshot);
        plan = default;
        if (!result.AllowsForwardTransition) return false;
        plan = Plan(snapshot, ManualHandoverSemanticEventType.ReleaseConfirmed,
            TaskPhase.Released, snapshot.Session.RoleBinding.ReceiverRobotId);
        return true;
    }

    public static bool TryPlanCompletion(
        ManualHandoverConditionSnapshot snapshot,
        ManualHandoverCompletionRun run,
        long nowMilliseconds,
        long requiredWindowMilliseconds,
        out ManualHandoverControlCommitPlan plan,
        out ManualHandoverConditionResult result)
    {
        result = EvaluateCompletion(snapshot, run, nowMilliseconds, requiredWindowMilliseconds);
        plan = default;
        if (!result.AllowsForwardTransition) return false;
        plan = Plan(snapshot, ManualHandoverSemanticEventType.CompletionConfirmed,
            TaskPhase.Independent, snapshot.Session.RoleBinding.ReceiverRobotId);
        return true;
    }

    private static ManualHandoverControlCommitPlan Plan(
        ManualHandoverConditionSnapshot snapshot,
        ManualHandoverSemanticEventType eventType,
        TaskPhase nextPhase,
        int nextOwnerId)
    {
        return new ManualHandoverControlCommitPlan(
            eventType, snapshot.Session.CoordinationSessionId,
            snapshot.Session.TargetBottleKey, snapshot.CurrentPhase, nextPhase,
            snapshot.OwnerType, snapshot.OwnerId,
            SharedControlOwnerType.Robot, nextOwnerId);
    }

    private static ManualHandoverConditionResult ValidateCompletionBase(
        ManualHandoverConditionSnapshot snapshot)
    {
        ManualHandoverConditionResult common = ValidateCommon(snapshot, TaskPhase.Released);
        if (!common.AllowsForwardTransition) return common;
        ManualHandoverConditionResult owner = ValidateOwner(
            snapshot, snapshot.Session.RoleBinding.ReceiverRobotId);
        if (!owner.AllowsForwardTransition) return owner;
        if (snapshot.FailureLatched != ManualHandoverConditionTruth.True
            && snapshot.FailureLatched != ManualHandoverConditionTruth.False)
            return Unknown(ManualHandoverValidationResult.EvidenceMissing);
        if (snapshot.FailureLatched == ManualHandoverConditionTruth.True)
            return False(ManualHandoverValidationResult.FailureLatched);
        if (snapshot.Receiver.Hold == ManualHandoverConditionTruth.False)
            return False(ManualHandoverValidationResult.ReceiverLostHold);
        if (snapshot.Giver.Hold == ManualHandoverConditionTruth.True)
            return False(ManualHandoverValidationResult.GiverStillHolding);
        return True();
    }

    private static ManualHandoverConditionResult ValidateCommon(
        ManualHandoverConditionSnapshot snapshot,
        TaskPhase requiredPhase)
    {
        if (snapshot.CurrentPhase != requiredPhase)
            return False(ManualHandoverValidationResult.WrongPhase);
        if (snapshot.LifecycleState == ManualHandoverSessionLifecycleState.Retired)
            return Unknown(ManualHandoverValidationResult.SessionRetired);
        if (snapshot.LifecycleState != ManualHandoverSessionLifecycleState.Active
            || !snapshot.Session.IsValid)
            return Unknown(ManualHandoverValidationResult.NoActiveSession);
        if (string.IsNullOrEmpty(snapshot.ObservedCoordinationSessionId))
            return Unknown(ManualHandoverValidationResult.EvidenceMissing);
        if (!string.Equals(snapshot.ObservedCoordinationSessionId,
            snapshot.Session.CoordinationSessionId, StringComparison.Ordinal))
            return False(ManualHandoverValidationResult.SessionMismatch);
        if (snapshot.HasStateAuthority != true)
            return Unknown(ManualHandoverValidationResult.EvidenceNonAuthoritative);

        ManualHandoverConditionResult giver = ValidateEvidence(snapshot.Giver);
        if (!giver.AllowsForwardTransition) return giver;
        ManualHandoverConditionResult receiver = ValidateEvidence(snapshot.Receiver);
        if (!receiver.AllowsForwardTransition) return receiver;

        CanonicalBottleIdentity giverKey = snapshot.Giver.ObjectKey.Value;
        CanonicalBottleIdentity receiverKey = snapshot.Receiver.ObjectKey.Value;
        if (giverKey != receiverKey)
            return False(ManualHandoverValidationResult.IdentityMismatch);
        if (giverKey != snapshot.Session.TargetBottleKey)
            return False(ManualHandoverValidationResult.TargetMismatch);
        return True();
    }

    private static ManualHandoverConditionResult ValidateEvidence(
        ManualHandoverHoldEvidence evidence)
    {
        if (!evidence.IsAuthorityAccepted)
            return Unknown(ManualHandoverValidationResult.EvidenceNonAuthoritative);
        if (!evidence.IsFresh)
            return Unknown(ManualHandoverValidationResult.EvidenceStale);
        if (evidence.Hold != ManualHandoverConditionTruth.True
            && evidence.Hold != ManualHandoverConditionTruth.False)
            return Unknown(ManualHandoverValidationResult.EvidenceMissing);
        if (!evidence.ObjectKey.HasValue || !evidence.ObjectKey.Value.IsValid)
            return Unknown(ManualHandoverValidationResult.IdentityUnavailable);
        return True();
    }

    private static ManualHandoverConditionResult ValidateOwner(
        ManualHandoverConditionSnapshot snapshot,
        int expectedRobotId)
    {
        if (!snapshot.OwnerAvailable)
            return Unknown(ManualHandoverValidationResult.OwnershipUnavailable);
        if (snapshot.OwnerType != SharedControlOwnerType.Robot
            || snapshot.OwnerId != expectedRobotId)
            return False(ManualHandoverValidationResult.OwnershipMismatch);
        return True();
    }
}
