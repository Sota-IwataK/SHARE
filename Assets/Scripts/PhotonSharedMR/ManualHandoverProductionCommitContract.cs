using System;

public enum ManualHandoverCommitRejection
{
    None = 0,
    RunnerUnavailable = 1,
    NoStateAuthority = 2,
    SessionUnavailable = 3,
    SessionMismatch = 4,
    ParticipantsDisconnected = 5,
    ControlStateMismatch = 6,
    ConditionNotTrue = 7,
    FsmRejected = 8,
    SequenceExhausted = 9,
    TimestampUnavailable = 10,
    NetworkEncodingFailed = 11
}

/// <summary>One immutable, authority-approved semantic change. The sequence is its publication barrier.</summary>
public readonly struct ManualHandoverCommittedSnapshot
{
    public ManualHandoverSemanticEventType EventType { get; }
    public string CoordinationSessionId { get; }
    public CanonicalBottleIdentity TargetBottleKey { get; }
    public TaskPhase FromPhase { get; }
    public TaskPhase ToPhase { get; }
    public SharedControlOwnerType PreviousOwnerType { get; }
    public int PreviousOwnerId { get; }
    public SharedControlOwnerType NewOwnerType { get; }
    public int NewOwnerId { get; }
    public int CommitSequence { get; }
    public long SharedTimestamp { get; }

    public ManualHandoverCommittedSnapshot(
        ManualHandoverControlCommitPlan plan, int commitSequence, long sharedTimestamp)
    {
        EventType = plan.EventType;
        CoordinationSessionId = plan.CoordinationSessionId;
        TargetBottleKey = plan.TargetBottleKey;
        FromPhase = plan.CurrentPhase;
        ToPhase = plan.NextPhase;
        PreviousOwnerType = plan.CurrentOwnerType;
        PreviousOwnerId = plan.CurrentOwnerId;
        NewOwnerType = plan.NextOwnerType;
        NewOwnerId = plan.NextOwnerId;
        CommitSequence = commitSequence;
        SharedTimestamp = sharedTimestamp;
    }
}

/// <summary>Pure authority-side gate. The Photon adapter publishes the result as one logical commit.</summary>
public static class ManualHandoverProductionCommitContract
{
    public static bool TryBuild(
        ManualHandoverSemanticEventType eventType,
        ManualHandoverConditionSnapshot evidence,
        ManualHandoverSession activeSession,
        SharedControlState current,
        bool participantsConnected,
        bool runnerAvailable,
        bool hasStateAuthority,
        ManualHandoverCompletionRun completionRun,
        long requiredCompletionWindowMilliseconds,
        long evidenceTimeMilliseconds,
        long commitTimestampMilliseconds,
        out ManualHandoverCommittedSnapshot commit,
        out ManualHandoverCommitRejection rejection,
        out ManualHandoverConditionResult condition)
    {
        commit = default;
        condition = default;
        if (!runnerAvailable) { rejection = ManualHandoverCommitRejection.RunnerUnavailable; return false; }
        if (!hasStateAuthority) { rejection = ManualHandoverCommitRejection.NoStateAuthority; return false; }
        if (!activeSession.IsValid || evidence.LifecycleState != ManualHandoverSessionLifecycleState.Active)
        { rejection = ManualHandoverCommitRejection.SessionUnavailable; return false; }
        if (!evidence.Session.IsValid
            || !string.Equals(activeSession.CoordinationSessionId,
                evidence.Session.CoordinationSessionId, StringComparison.Ordinal)
            || activeSession.TargetBottleKey != evidence.Session.TargetBottleKey
            || activeSession.RoleBinding.GiverRobotId != evidence.Session.RoleBinding.GiverRobotId
            || activeSession.RoleBinding.ReceiverRobotId != evidence.Session.RoleBinding.ReceiverRobotId
            || activeSession.RoleBinding.GiverParticipantId
                != evidence.Session.RoleBinding.GiverParticipantId
            || activeSession.RoleBinding.ReceiverParticipantId
                != evidence.Session.RoleBinding.ReceiverParticipantId
            || activeSession.CreatedSequence != evidence.Session.CreatedSequence
            || activeSession.CreatedTimestamp != evidence.Session.CreatedTimestamp)
        { rejection = ManualHandoverCommitRejection.SessionMismatch; return false; }
        if (!participantsConnected)
        { rejection = ManualHandoverCommitRejection.ParticipantsDisconnected; return false; }
        if (current.sequence < 0 || current.sequence == int.MaxValue)
        { rejection = ManualHandoverCommitRejection.SequenceExhausted; return false; }
        if (evidenceTimeMilliseconds < 0 || commitTimestampMilliseconds <= current.shared_timestamp)
        { rejection = ManualHandoverCommitRejection.TimestampUnavailable; return false; }

        ManualHandoverControlCommitPlan plan;
        bool allowed;
        switch (eventType)
        {
            case ManualHandoverSemanticEventType.TransferConfirmed:
                allowed = ManualHandoverConditionContract.TryPlanTransfer(
                    evidence, out plan, out condition);
                break;
            case ManualHandoverSemanticEventType.ReleaseConfirmed:
                allowed = ManualHandoverConditionContract.TryPlanRelease(
                    evidence, out plan, out condition);
                break;
            case ManualHandoverSemanticEventType.CompletionConfirmed:
                allowed = ManualHandoverConditionContract.TryPlanCompletion(
                    evidence, completionRun, evidenceTimeMilliseconds,
                    requiredCompletionWindowMilliseconds, out plan, out condition);
                break;
            default:
                rejection = ManualHandoverCommitRejection.ConditionNotTrue;
                return false;
        }
        if (!allowed)
        { rejection = ManualHandoverCommitRejection.ConditionNotTrue; return false; }
        if (current.task_phase != plan.CurrentPhase
            || current.owner_type != plan.CurrentOwnerType
            || current.owner_id != plan.CurrentOwnerId)
        { rejection = ManualHandoverCommitRejection.ControlStateMismatch; return false; }

        CoordinationInputSnapshot guards = new CoordinationInputSnapshot(
            coordinationRequested: false,
            readyConditionMet: false,
            transferConditionMet: eventType == ManualHandoverSemanticEventType.TransferConfirmed,
            releaseConditionMet: eventType == ManualHandoverSemanticEventType.ReleaseConfirmed,
            completionConditionMet: eventType == ManualHandoverSemanticEventType.CompletionConfirmed,
            participantsConnected: participantsConnected,
            inputsFresh: evidence.Giver.IsFresh && evidence.Receiver.IsFresh,
            ownershipConsistent: current.owner_type == SharedControlOwnerType.Robot
                && current.owner_id == evidence.Session.RoleBinding.GiverRobotId);
        if (!CoordinationStateMachine.TryTransition(current.task_phase, plan.NextPhase,
                guards, out _, out _))
        { rejection = ManualHandoverCommitRejection.FsmRejected; return false; }

        commit = new ManualHandoverCommittedSnapshot(
            plan, current.sequence + 1, commitTimestampMilliseconds);
        rejection = ManualHandoverCommitRejection.None;
        return true;
    }

    /// <summary>Remote reader accepts only the phase/owner tuple published with the barrier sequence.</summary>
    public static bool IsValidObservation(
        SharedControlState observed, ManualHandoverCommittedSnapshot commit)
    {
        return commit.CommitSequence > 0
            && !string.IsNullOrWhiteSpace(commit.CoordinationSessionId)
            && commit.TargetBottleKey.IsValid
            && observed.sequence == commit.CommitSequence
            && observed.shared_timestamp == commit.SharedTimestamp
            && observed.task_phase == commit.ToPhase
            && observed.owner_type == commit.NewOwnerType
            && observed.owner_id == commit.NewOwnerId
            && ((commit.EventType == ManualHandoverSemanticEventType.TransferConfirmed
                    && commit.FromPhase == TaskPhase.Ready && commit.ToPhase == TaskPhase.Transfer
                    && commit.PreviousOwnerType == SharedControlOwnerType.Robot
                    && commit.NewOwnerType == SharedControlOwnerType.Robot
                    && commit.PreviousOwnerId == commit.NewOwnerId)
                || (commit.EventType == ManualHandoverSemanticEventType.ReleaseConfirmed
                    && commit.FromPhase == TaskPhase.Transfer && commit.ToPhase == TaskPhase.Released
                    && commit.PreviousOwnerType == SharedControlOwnerType.Robot
                    && commit.NewOwnerType == SharedControlOwnerType.Robot
                    && commit.PreviousOwnerId != commit.NewOwnerId)
                || (commit.EventType == ManualHandoverSemanticEventType.CompletionConfirmed
                    && commit.FromPhase == TaskPhase.Released && commit.ToPhase == TaskPhase.Independent
                    && commit.PreviousOwnerType == SharedControlOwnerType.Robot
                    && commit.NewOwnerType == SharedControlOwnerType.Robot
                    && commit.PreviousOwnerId == commit.NewOwnerId));
    }
}
