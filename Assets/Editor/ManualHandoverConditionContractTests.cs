#if UNITY_EDITOR
using NUnit.Framework;

public sealed class ManualHandoverConditionContractTests
{
    private static readonly CanonicalBottleIdentity Target =
        new CanonicalBottleIdentity("tracker-a", "bottle-session-a", 42UL);
    private static readonly CanonicalBottleIdentity Other =
        new CanonicalBottleIdentity("tracker-b", "bottle-session-a", 42UL);

    private static ManualHandoverSession Session()
    {
        Assert.IsTrue(ManualHandoverRoleBinding.TryCreate(
            SharedMRParticipantId.User2, 10, SharedMRParticipantId.User1, 20,
            out ManualHandoverRoleBinding roles));
        Assert.IsTrue(ManualHandoverSession.TryCreate(
            "coordination-session-a", roles, Target, 7UL, 900UL,
            out ManualHandoverSession session));
        return session;
    }

    private static ManualHandoverHoldEvidence Evidence(
        ManualHandoverConditionTruth hold,
        CanonicalBottleIdentity? key = null,
        bool fresh = true,
        bool authorityAccepted = true)
    {
        return new ManualHandoverHoldEvidence(hold, key ?? Target, fresh, authorityAccepted);
    }

    private static ManualHandoverConditionSnapshot Snapshot(
        TaskPhase phase,
        ManualHandoverConditionTruth giver,
        ManualHandoverConditionTruth receiver,
        ManualHandoverHoldEvidence? giverEvidence = null,
        ManualHandoverHoldEvidence? receiverEvidence = null,
        int? ownerId = null,
        bool ownerAvailable = true,
        ManualHandoverSessionLifecycleState lifecycle = ManualHandoverSessionLifecycleState.Active,
        string observedSessionId = "coordination-session-a",
        bool? hasStateAuthority = true,
        ManualHandoverConditionTruth failureLatched = ManualHandoverConditionTruth.False)
    {
        return new ManualHandoverConditionSnapshot(
            phase, lifecycle, Session(), observedSessionId, hasStateAuthority,
            giverEvidence ?? Evidence(giver), receiverEvidence ?? Evidence(receiver),
            ownerAvailable, SharedControlOwnerType.Robot,
            ownerId ?? (phase == TaskPhase.Released ? 20 : 10), failureLatched);
    }

    private static void AssertResult(
        ManualHandoverConditionResult result,
        ManualHandoverConditionTruth truth,
        ManualHandoverValidationResult reason)
    {
        Assert.AreEqual(truth, result.Truth);
        Assert.AreEqual(reason, result.Reason);
        Assert.AreEqual(truth == ManualHandoverConditionTruth.True,
            result.AllowsForwardTransition);
    }

    [Test]
    public void T01_BothHoldSameTargetPlansTransferWithoutChangingOwner()
    {
        var snapshot = Snapshot(TaskPhase.Ready,
            ManualHandoverConditionTruth.True, ManualHandoverConditionTruth.True);
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(snapshot),
            ManualHandoverConditionTruth.True, ManualHandoverValidationResult.Accepted);
        Assert.IsTrue(ManualHandoverConditionContract.TryPlanTransfer(
            snapshot, out ManualHandoverControlCommitPlan plan, out _));
        Assert.AreEqual(ManualHandoverSemanticEventType.TransferConfirmed, plan.EventType);
        Assert.AreEqual(TaskPhase.Ready, plan.CurrentPhase);
        Assert.AreEqual(TaskPhase.Transfer, plan.NextPhase);
        Assert.AreEqual(10, plan.CurrentOwnerId);
        Assert.AreEqual(10, plan.NextOwnerId);
    }

    [Test]
    public void T02_ReceiverFalse()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(Snapshot(
            TaskPhase.Ready, ManualHandoverConditionTruth.True,
            ManualHandoverConditionTruth.False)),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.ReceiverNotHolding);
    }

    [Test]
    public void T03_ReceiverUnknown()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(Snapshot(
            TaskPhase.Ready, ManualHandoverConditionTruth.True,
            ManualHandoverConditionTruth.Unknown)),
            ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.EvidenceMissing);
    }

    [Test]
    public void T04_StaleEvidence()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(Snapshot(
            TaskPhase.Ready, ManualHandoverConditionTruth.True,
            ManualHandoverConditionTruth.True,
            receiverEvidence: Evidence(ManualHandoverConditionTruth.True, fresh: false))),
            ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.EvidenceStale);
    }

    [Test]
    public void T05_DifferentCanonicalKey()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(Snapshot(
            TaskPhase.Ready, ManualHandoverConditionTruth.True,
            ManualHandoverConditionTruth.True,
            receiverEvidence: Evidence(ManualHandoverConditionTruth.True, Other))),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.IdentityMismatch);
    }

    [Test]
    public void T06_OwnerIsNotGiver()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(Snapshot(
            TaskPhase.Ready, ManualHandoverConditionTruth.True,
            ManualHandoverConditionTruth.True, ownerId: 20)),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.OwnershipMismatch);
    }

    [Test]
    public void R01_ReceiverHoldsAfterGiverReleases()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateRelease(Snapshot(
            TaskPhase.Transfer, ManualHandoverConditionTruth.False,
            ManualHandoverConditionTruth.True)),
            ManualHandoverConditionTruth.True, ManualHandoverValidationResult.Accepted);
    }

    [Test]
    public void R02_BothStillHold()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateRelease(Snapshot(
            TaskPhase.Transfer, ManualHandoverConditionTruth.True,
            ManualHandoverConditionTruth.True)),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.GiverStillHolding);
    }

    [Test]
    public void R03_ReceiverLosesHold()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateRelease(Snapshot(
            TaskPhase.Transfer, ManualHandoverConditionTruth.False,
            ManualHandoverConditionTruth.False)),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.ReceiverLostHold);
    }

    [Test]
    public void R04_ReceiverUnknown()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateRelease(Snapshot(
            TaskPhase.Transfer, ManualHandoverConditionTruth.False,
            ManualHandoverConditionTruth.Unknown)),
            ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.EvidenceMissing);
    }

    [Test]
    public void R05_IdentityMismatch()
    {
        AssertResult(ManualHandoverConditionContract.EvaluateRelease(Snapshot(
            TaskPhase.Transfer, ManualHandoverConditionTruth.False,
            ManualHandoverConditionTruth.True,
            receiverEvidence: Evidence(ManualHandoverConditionTruth.True, Other))),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.IdentityMismatch);
    }

    private static ManualHandoverCompletionRun Advance(
        ManualHandoverCompletionRun previous,
        ManualHandoverConditionSnapshot snapshot,
        long time)
    {
        return ManualHandoverConditionContract.AdvanceCompletionRun(previous, snapshot,
            time, maximumSampleGapMilliseconds: 200);
    }

    [Test]
    public void C01_ReceiverOnlyHoldStableForInjectedWindow()
    {
        var snapshot = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        var run = Advance(default, snapshot, 1000);
        run = Advance(run, snapshot, 1200);
        run = Advance(run, snapshot, 1400);
        run = Advance(run, snapshot, 1500);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(
            snapshot, run, 1500, requiredWindowMilliseconds: 500),
            ManualHandoverConditionTruth.True, ManualHandoverValidationResult.Accepted);
    }

    [Test]
    public void C02_StableDurationBelowWindow()
    {
        var snapshot = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        var run = Advance(default, snapshot, 1000);
        run = Advance(run, snapshot, 1200);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(snapshot, run, 1200, 500),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.StabilityWindowNotMet);
    }

    [Test]
    public void C03_ReceiverHoldLossResetsStability()
    {
        var good = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        var lost = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.False);
        var run = Advance(default, good, 1000);
        run = Advance(run, lost, 1200);
        Assert.IsFalse(run.IsTracking);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(lost, run, 1200, 500),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.ReceiverLostHold);
        run = Advance(run, good, 1400);
        run = Advance(run, good, 1500);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(good, run, 1500, 500),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.StabilityWindowNotMet);
    }

    [Test]
    public void C04_GiverRegraspResetsStability()
    {
        var good = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        var regrasp = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.True, ManualHandoverConditionTruth.True);
        var run = Advance(default, good, 1000);
        run = Advance(run, regrasp, 1200);
        Assert.IsFalse(run.IsTracking);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(regrasp, run, 1200, 500),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.GiverStillHolding);
        run = Advance(run, good, 1400);
        run = Advance(run, good, 1500);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(good, run, 1500, 500),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.StabilityWindowNotMet);
    }

    [Test]
    public void C05_StaleObservationIsUnknownAndResetsStability()
    {
        var good = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        var stale = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True,
            receiverEvidence: Evidence(ManualHandoverConditionTruth.True, fresh: false));
        var run = Advance(default, good, 1000);
        run = Advance(run, stale, 1200);
        Assert.IsFalse(run.IsTracking);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(stale, run, 1200, 500),
            ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.EvidenceStale);
    }

    [Test]
    public void C06_OwnerIsNotReceiver()
    {
        var snapshot = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True,
            ownerId: 10);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(
            snapshot, default, 1000, 500),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.OwnershipMismatch);
    }

    private static CoordinationInputSnapshot FsmInputs(bool transfer = true,
        bool release = true, bool completion = true)
    {
        return new CoordinationInputSnapshot(true, true, transfer, release, completion,
            true, true, true);
    }

    [Test]
    public void F01_ReadyToReleasedDirectIsRejected()
    {
        Assert.IsFalse(CoordinationStateMachine.TryTransition(
            TaskPhase.Ready, TaskPhase.Released, FsmInputs(),
            out TaskPhase next, out CoordinationTransitionRejectionReason reason));
        Assert.AreEqual(TaskPhase.Ready, next);
        Assert.AreEqual(CoordinationTransitionRejectionReason.IllegalTransition, reason);
    }

    [Test]
    public void F02_TransferToIndependentDirectIsRejected()
    {
        Assert.IsFalse(CoordinationStateMachine.TryTransition(
            TaskPhase.Transfer, TaskPhase.Independent, FsmInputs(),
            out TaskPhase next, out CoordinationTransitionRejectionReason reason));
        Assert.AreEqual(TaskPhase.Transfer, next);
        Assert.AreEqual(CoordinationTransitionRejectionReason.IllegalTransition, reason);
    }

    [Test]
    public void F03_UnknownDoesNotOpenFsmGuardOrProducePlan()
    {
        var snapshot = Snapshot(TaskPhase.Ready,
            ManualHandoverConditionTruth.True, ManualHandoverConditionTruth.Unknown);
        Assert.IsFalse(ManualHandoverConditionContract.TryPlanTransfer(
            snapshot, out _, out ManualHandoverConditionResult result));
        AssertResult(result, ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.EvidenceMissing);
        Assert.IsFalse(CoordinationStateMachine.TryTransition(TaskPhase.Ready,
            TaskPhase.Transfer, FsmInputs(transfer: result.AllowsForwardTransition),
            out TaskPhase next, out CoordinationTransitionRejectionReason reason));
        Assert.AreEqual(TaskPhase.Ready, next);
        Assert.AreEqual(CoordinationTransitionRejectionReason.TransferConditionNotMet, reason);
    }

    [Test]
    public void F04_ReleasePlanContainsSinglePhaseAndOwnershipTuple()
    {
        var snapshot = Snapshot(TaskPhase.Transfer,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        Assert.IsTrue(ManualHandoverConditionContract.TryPlanRelease(
            snapshot, out ManualHandoverControlCommitPlan plan, out _));
        Assert.AreEqual(ManualHandoverSemanticEventType.ReleaseConfirmed, plan.EventType);
        Assert.AreEqual("coordination-session-a", plan.CoordinationSessionId);
        Assert.AreEqual(Target, plan.TargetBottleKey);
        Assert.AreEqual(TaskPhase.Transfer, plan.CurrentPhase);
        Assert.AreEqual(SharedControlOwnerType.Robot, plan.CurrentOwnerType);
        Assert.AreEqual(10, plan.CurrentOwnerId);
        Assert.AreEqual(TaskPhase.Released, plan.NextPhase);
        Assert.AreEqual(SharedControlOwnerType.Robot, plan.NextOwnerType);
        Assert.AreEqual(20, plan.NextOwnerId);
    }

    [Test]
    public void F05_CompletionPlanRetainsReceiverOwnership()
    {
        var snapshot = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        var run = Advance(default, snapshot, 1000);
        run = Advance(run, snapshot, 1200);
        run = Advance(run, snapshot, 1400);
        run = Advance(run, snapshot, 1500);
        Assert.IsTrue(ManualHandoverConditionContract.TryPlanCompletion(
            snapshot, run, 1500, 500,
            out ManualHandoverControlCommitPlan plan, out _));
        Assert.AreEqual(ManualHandoverSemanticEventType.CompletionConfirmed, plan.EventType);
        Assert.AreEqual(TaskPhase.Independent, plan.NextPhase);
        Assert.AreEqual(20, plan.CurrentOwnerId);
        Assert.AreEqual(20, plan.NextOwnerId);
    }

    [Test]
    public void F06_DuplicatePureEvaluationDoesNotAdvanceSequenceOrRun()
    {
        var snapshot = Snapshot(TaskPhase.Transfer,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        var first = ManualHandoverConditionContract.EvaluateRelease(snapshot);
        var second = ManualHandoverConditionContract.EvaluateRelease(snapshot);
        Assert.AreEqual(first.Truth, second.Truth);
        Assert.AreEqual(first.Reason, second.Reason);
        Assert.AreEqual(TaskPhase.Transfer, snapshot.CurrentPhase);
        Assert.AreEqual(7UL, snapshot.Session.CreatedSequence);
        Assert.IsTrue(ManualHandoverConditionContract.TryPlanRelease(snapshot, out var a, out _));
        Assert.IsTrue(ManualHandoverConditionContract.TryPlanRelease(snapshot, out var b, out _));
        Assert.AreEqual(a.EventType, b.EventType);
        Assert.AreEqual(a.NextPhase, b.NextPhase);
        Assert.AreEqual(snapshot.OwnerId, a.CurrentOwnerId);
        Assert.AreEqual(snapshot.OwnerId, b.CurrentOwnerId);
    }

    [Test]
    public void MissingCanonicalKeyIsUnknownWithoutObjectIdFallback()
    {
        var missing = new ManualHandoverHoldEvidence(
            ManualHandoverConditionTruth.True, null, true, true);
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(Snapshot(
            TaskPhase.Ready, ManualHandoverConditionTruth.True,
            ManualHandoverConditionTruth.True, receiverEvidence: missing)),
            ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.IdentityUnavailable);
    }

    [Test]
    public void SessionAndBottleSessionIdsAreDistinctChecks()
    {
        var wrongCoordination = Snapshot(TaskPhase.Ready,
            ManualHandoverConditionTruth.True, ManualHandoverConditionTruth.True,
            observedSessionId: "other-coordination-session");
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(wrongCoordination),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.SessionMismatch);
        var differentTarget = new CanonicalBottleIdentity(
            "tracker-a", "other-bottle-session", 42UL);
        var wrongBottle = Snapshot(TaskPhase.Ready,
            ManualHandoverConditionTruth.True, ManualHandoverConditionTruth.True,
            giverEvidence: Evidence(ManualHandoverConditionTruth.True, differentTarget),
            receiverEvidence: Evidence(ManualHandoverConditionTruth.True, differentTarget));
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(wrongBottle),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.TargetMismatch);
    }

    [Test]
    public void NoSessionRetiredAndAuthorityUnknownFailClosed()
    {
        var noSession = Snapshot(TaskPhase.Ready,
            ManualHandoverConditionTruth.True, ManualHandoverConditionTruth.True,
            lifecycle: ManualHandoverSessionLifecycleState.NoSession);
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(noSession),
            ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.NoActiveSession);
        var retired = Snapshot(TaskPhase.Ready,
            ManualHandoverConditionTruth.True, ManualHandoverConditionTruth.True,
            lifecycle: ManualHandoverSessionLifecycleState.Retired);
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(retired),
            ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.SessionRetired);
        var authorityUnknown = Snapshot(TaskPhase.Ready,
            ManualHandoverConditionTruth.True, ManualHandoverConditionTruth.True,
            hasStateAuthority: null);
        AssertResult(ManualHandoverConditionContract.EvaluateTransfer(authorityUnknown),
            ManualHandoverConditionTruth.Unknown,
            ManualHandoverValidationResult.EvidenceNonAuthoritative);
    }

    [Test]
    public void FailureLatchAndSampleGapPreventCompletion()
    {
        var failed = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True,
            failureLatched: ManualHandoverConditionTruth.True);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(failed, default, 1000, 500),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.FailureLatched);

        var good = Snapshot(TaskPhase.Released,
            ManualHandoverConditionTruth.False, ManualHandoverConditionTruth.True);
        var run = Advance(default, good, 1000);
        run = Advance(run, good, 1300);
        Assert.AreEqual(1300L, run.StartedAtMilliseconds);
        AssertResult(ManualHandoverConditionContract.EvaluateCompletion(good, run, 1300, 500),
            ManualHandoverConditionTruth.False,
            ManualHandoverValidationResult.StabilityWindowNotMet);
    }
}
#endif
