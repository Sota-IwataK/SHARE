#if UNITY_EDITOR
using NUnit.Framework;

public sealed class ManualHandoverProductionCommitTests
{
    private static readonly CanonicalBottleIdentity Target =
        new CanonicalBottleIdentity("tracker-a", "bottle-session-a", 42UL);

    private static ManualHandoverSession Session(int giverId = 10, int receiverId = 20,
        string sessionId = "coordination-session-a")
    {
        Assert.IsTrue(ManualHandoverRoleBinding.TryCreate(
            giverId == 10 ? SharedMRParticipantId.User2 : SharedMRParticipantId.User1,
            giverId,
            receiverId == 20 ? SharedMRParticipantId.User1 : SharedMRParticipantId.User2,
            receiverId, out ManualHandoverRoleBinding roles));
        Assert.IsTrue(ManualHandoverSession.TryCreate(sessionId, roles, Target,
            7UL, 900UL, out ManualHandoverSession session));
        return session;
    }

    private static ManualHandoverConditionSnapshot Evidence(TaskPhase phase,
        ManualHandoverConditionTruth giver, ManualHandoverConditionTruth receiver,
        ManualHandoverSession? session = null,
        ManualHandoverSessionLifecycleState lifecycle = ManualHandoverSessionLifecycleState.Active,
        bool fresh = true, string observedSession = "coordination-session-a")
    {
        ManualHandoverSession active = session ?? Session();
        return new ManualHandoverConditionSnapshot(
            phase, lifecycle, active, observedSession, true,
            new ManualHandoverHoldEvidence(giver, Target, fresh, true),
            new ManualHandoverHoldEvidence(receiver, Target, fresh, true),
            true, SharedControlOwnerType.Robot,
            phase == TaskPhase.Released ? active.RoleBinding.ReceiverRobotId
                : active.RoleBinding.GiverRobotId,
            ManualHandoverConditionTruth.False);
    }

    private static SharedControlState Control(TaskPhase phase, int owner, int sequence = 5,
        long timestamp = 800)
    {
        return new SharedControlState
        {
            target_id = 42,
            owner_type = SharedControlOwnerType.Robot,
            owner_id = owner,
            task_phase = phase,
            sequence = sequence,
            shared_timestamp = timestamp
        };
    }

    private static bool Build(ManualHandoverSemanticEventType eventType,
        ManualHandoverConditionSnapshot evidence, SharedControlState current,
        out ManualHandoverCommittedSnapshot commit,
        out ManualHandoverCommitRejection rejection,
        ManualHandoverSession? activeSession = null,
        bool connected = true, bool runnerAvailable = true,
        bool stateAuthority = true, ManualHandoverCompletionRun run = default,
        long requiredWindow = 0)
    {
        return ManualHandoverProductionCommitContract.TryBuild(
            eventType, evidence, activeSession ?? Session(), current, connected,
            runnerAvailable, stateAuthority, run, requiredWindow,
            evidenceTimeMilliseconds: 1000,
            commitTimestampMilliseconds: current.shared_timestamp >= 1001
                ? current.shared_timestamp + 1 : 1001,
            out commit, out rejection, out _);
    }

    private static SharedControlState Applied(SharedControlState previous,
        ManualHandoverCommittedSnapshot commit)
    {
        previous.task_phase = commit.ToPhase;
        previous.owner_type = commit.NewOwnerType;
        previous.owner_id = commit.NewOwnerId;
        previous.sequence = commit.CommitSequence;
        previous.shared_timestamp = commit.SharedTimestamp;
        return previous;
    }

    private static ManualHandoverCommittedSnapshot Release(out SharedControlState before)
    {
        before = Control(TaskPhase.Transfer, 10);
        Assert.IsTrue(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            Evidence(TaskPhase.Transfer, ManualHandoverConditionTruth.False,
                ManualHandoverConditionTruth.True), before,
            out ManualHandoverCommittedSnapshot commit, out _));
        return commit;
    }

    [Test]
    public void P01_ReleaseBuildsTransferGiverToReleasedReceiver()
    {
        var commit = Release(out _);
        Assert.AreEqual(TaskPhase.Transfer, commit.FromPhase);
        Assert.AreEqual(10, commit.PreviousOwnerId);
        Assert.AreEqual(TaskPhase.Released, commit.ToPhase);
        Assert.AreEqual(20, commit.NewOwnerId);
        Assert.AreEqual(ManualHandoverSemanticEventType.ReleaseConfirmed, commit.EventType);
    }

    [Test]
    public void P02_BarrierReaderRejectsReleasedWithGiver()
    {
        var commit = Release(out SharedControlState before);
        var invalid = Applied(before, commit);
        invalid.owner_id = 10;
        Assert.IsFalse(ManualHandoverProductionCommitContract.IsValidObservation(
            invalid, commit));
    }

    [Test]
    public void P03_BarrierReaderRejectsTransferWithReceiver()
    {
        var commit = Release(out SharedControlState before);
        var invalid = Applied(before, commit);
        invalid.task_phase = TaskPhase.Transfer;
        Assert.IsFalse(ManualHandoverProductionCommitContract.IsValidObservation(
            invalid, commit));
    }

    [Test]
    public void P04_BarrierReaderRequiresMatchingPhaseOwnerEventSequenceAndTimestamp()
    {
        var commit = Release(out SharedControlState before);
        var observed = Applied(before, commit);
        Assert.IsTrue(ManualHandoverProductionCommitContract.IsValidObservation(observed, commit));
        Assert.AreEqual(6, commit.CommitSequence);
        Assert.AreEqual(1001L, commit.SharedTimestamp);
        Assert.AreEqual("coordination-session-a", commit.CoordinationSessionId);
        Assert.AreEqual(Target, commit.TargetBottleKey);
        observed.sequence++;
        Assert.IsFalse(ManualHandoverProductionCommitContract.IsValidObservation(observed, commit));
        observed.sequence--;
        observed.shared_timestamp++;
        Assert.IsFalse(ManualHandoverProductionCommitContract.IsValidObservation(observed, commit));
    }

    [Test]
    public void P05_DuplicateReleaseCannotIncrementCommitSequenceTwice()
    {
        var commit = Release(out SharedControlState before);
        var after = Applied(before, commit);
        Assert.IsFalse(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            Evidence(TaskPhase.Transfer, ManualHandoverConditionTruth.False,
                ManualHandoverConditionTruth.True), after,
            out ManualHandoverCommittedSnapshot duplicate,
            out ManualHandoverCommitRejection rejection));
        Assert.AreEqual(ManualHandoverCommitRejection.ControlStateMismatch, rejection);
        Assert.AreEqual(6, after.sequence);
        Assert.AreEqual(0, duplicate.CommitSequence);
    }

    [Test]
    public void P06_DuplicateReleaseProducesNoSecondEventCandidate()
    {
        var commit = Release(out SharedControlState before);
        var after = Applied(before, commit);
        Assert.AreEqual(ManualHandoverSemanticEventType.ReleaseConfirmed, commit.EventType);
        Assert.IsFalse(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            Evidence(TaskPhase.Transfer, ManualHandoverConditionTruth.False,
                ManualHandoverConditionTruth.True), after, out var duplicate, out _));
        Assert.IsNull(duplicate.CoordinationSessionId);
    }

    private static ManualHandoverCompletionRun StableRun(
        ManualHandoverConditionSnapshot evidence)
    {
        var run = ManualHandoverConditionContract.AdvanceCompletionRun(
            default, evidence, 500, 200);
        run = ManualHandoverConditionContract.AdvanceCompletionRun(run, evidence, 700, 200);
        run = ManualHandoverConditionContract.AdvanceCompletionRun(run, evidence, 900, 200);
        return ManualHandoverConditionContract.AdvanceCompletionRun(run, evidence, 1000, 200);
    }

    [Test]
    public void P07_CompletionBuildsIndependentWithReceiverOwner()
    {
        var evidence = Evidence(TaskPhase.Released, ManualHandoverConditionTruth.False,
            ManualHandoverConditionTruth.True);
        Assert.IsTrue(Build(ManualHandoverSemanticEventType.CompletionConfirmed,
            evidence, Control(TaskPhase.Released, 20), out var commit, out _,
            run: StableRun(evidence), requiredWindow: 500));
        Assert.AreEqual(TaskPhase.Independent, commit.ToPhase);
        Assert.AreEqual(20, commit.PreviousOwnerId);
        Assert.AreEqual(20, commit.NewOwnerId);
        Assert.AreEqual(ManualHandoverSemanticEventType.CompletionConfirmed, commit.EventType);
    }

    [Test]
    public void P08_IndependentReceiverIsAValidObservedCompletion()
    {
        var evidence = Evidence(TaskPhase.Released, ManualHandoverConditionTruth.False,
            ManualHandoverConditionTruth.True);
        var before = Control(TaskPhase.Released, 20);
        Assert.IsTrue(Build(ManualHandoverSemanticEventType.CompletionConfirmed,
            evidence, before, out var commit, out _,
            run: StableRun(evidence), requiredWindow: 500));
        Assert.IsTrue(ManualHandoverProductionCommitContract.IsValidObservation(
            Applied(before, commit), commit));
    }

    [Test]
    public void P09_NewSessionChecksActualOwnerAgainstGiverRole()
    {
        var after = Control(TaskPhase.Independent, 20);
        Assert.IsFalse(ManualHandoverOwnershipSemantics.IsCurrentGiverOwner(
            after, Session()));
        Assert.IsTrue(ManualHandoverOwnershipSemantics.IsCurrentGiverOwner(
            after, Session(20, 10, "next-coordination-session")));
    }

    [Test]
    public void P10_UnknownPredicateBuildsNoProductionCommit()
    {
        Assert.IsFalse(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            Evidence(TaskPhase.Transfer, ManualHandoverConditionTruth.False,
                ManualHandoverConditionTruth.Unknown),
            Control(TaskPhase.Transfer, 10), out var commit, out var rejection));
        Assert.AreEqual(ManualHandoverCommitRejection.ConditionNotTrue, rejection);
        Assert.AreEqual(0, commit.CommitSequence);
    }

    [Test]
    public void P11_StaleWrongSessionAndRetiredSessionBuildNoCommit()
    {
        var current = Control(TaskPhase.Transfer, 10);
        Assert.IsFalse(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            Evidence(TaskPhase.Transfer, ManualHandoverConditionTruth.False,
                ManualHandoverConditionTruth.True, fresh: false), current,
            out _, out var stale));
        Assert.AreEqual(ManualHandoverCommitRejection.ConditionNotTrue, stale);
        Assert.IsFalse(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            Evidence(TaskPhase.Transfer, ManualHandoverConditionTruth.False,
                ManualHandoverConditionTruth.True), current,
            out _, out var wrongSession,
            activeSession: Session(10, 20, "other-coordination-session")));
        Assert.AreEqual(ManualHandoverCommitRejection.SessionMismatch, wrongSession);
        Assert.IsFalse(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            Evidence(TaskPhase.Transfer, ManualHandoverConditionTruth.False,
                ManualHandoverConditionTruth.True,
                lifecycle: ManualHandoverSessionLifecycleState.Retired), current,
            out _, out var retired));
        Assert.AreEqual(ManualHandoverCommitRejection.SessionUnavailable, retired);
    }

    [Test]
    public void P12_DisconnectAndAuthorityLossBuildNoPartialCommit()
    {
        var current = Control(TaskPhase.Transfer, 10);
        var evidence = Evidence(TaskPhase.Transfer, ManualHandoverConditionTruth.False,
            ManualHandoverConditionTruth.True);
        Assert.IsFalse(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            evidence, current, out var disconnected, out var disconnectReason,
            connected: false));
        Assert.AreEqual(ManualHandoverCommitRejection.ParticipantsDisconnected,
            disconnectReason);
        Assert.AreEqual(0, disconnected.CommitSequence);
        Assert.IsFalse(Build(ManualHandoverSemanticEventType.ReleaseConfirmed,
            evidence, current, out var noAuthority, out var authorityReason,
            stateAuthority: false));
        Assert.AreEqual(ManualHandoverCommitRejection.NoStateAuthority,
            authorityReason);
        Assert.AreEqual(0, noAuthority.CommitSequence);
        Assert.AreEqual(TaskPhase.Transfer, current.task_phase);
        Assert.AreEqual(10, current.owner_id);
        Assert.AreEqual(5, current.sequence);
    }
}
#endif
