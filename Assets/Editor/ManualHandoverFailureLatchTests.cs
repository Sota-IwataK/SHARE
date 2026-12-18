#if UNITY_EDITOR
using NUnit.Framework;

public sealed class ManualHandoverFailureLatchTests
{
    private static readonly CanonicalBottleIdentity Target =
        new CanonicalBottleIdentity("tracker-a", "bottle-session-a", 42UL);

    private static ManualHandoverSession Session(string id = "coordination-a")
    {
        Assert.IsTrue(ManualHandoverRoleBinding.TryCreate(
            SharedMRParticipantId.User1, 10, SharedMRParticipantId.User2, 20,
            out ManualHandoverRoleBinding roles));
        Assert.IsTrue(ManualHandoverSession.TryCreate(
            id, roles, Target, 7UL, 100UL, out ManualHandoverSession session));
        return session;
    }

    private static PairSemanticState Pair(SharedMRParticipantId id, bool holds)
    {
        return new PairSemanticState
        {
            participant_id = id, valid = true, holds_object = holds,
            canonical_held_key = Target, source_sequence = 9UL,
            session_id = "writer-" + id, receive_time = 90L, receive_tick = 5
        };
    }

    private static ManualHandoverFailureObservation Evidence(
        TaskPhase phase = TaskPhase.Transfer, bool giver = false, bool receiver = false,
        bool connected = true, bool continuous = true,
        ManualHandoverSessionLifecycleState lifecycle = ManualHandoverSessionLifecycleState.Active,
        PairSemanticState? giverPair = null, PairSemanticState? receiverPair = null,
        ManualHandoverSession? session = null,
        int? ownerId = null)
    {
        return new ManualHandoverFailureObservation(
            lifecycle, session ?? Session(), phase, SharedControlOwnerType.Robot,
            ownerId ?? (phase == TaskPhase.Released ? 20 : 10),
            giverPair ?? Pair(SharedMRParticipantId.User1, giver),
            receiverPair ?? Pair(SharedMRParticipantId.User2, receiver),
            true, continuous, connected, 100L, 10L, 20L, 50L);
    }

    private static ManualHandoverFailureState Advance(
        ManualHandoverFailureObservation observation,
        ManualHandoverFailureState current = ManualHandoverFailureState.Clear)
        => ManualHandoverFailureLatchContract.Advance(current, observation, out _);

    [Test] public void F01_ValidNewSessionStartsClear()
    {
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            ManualHandoverFailureLatchContract.BeginSession(
                ManualHandoverSessionLifecycleState.Active, Session()));
    }

    [Test] public void F02_NoOrInvalidSessionCannotInventClear()
    {
        Assert.AreEqual(ManualHandoverFailureState.Unknown,
            ManualHandoverFailureLatchContract.BeginSession(
                ManualHandoverSessionLifecycleState.NoSession, default));
        Assert.AreEqual(ManualHandoverFailureState.Unknown,
            ManualHandoverFailureLatchContract.BeginSession(
                ManualHandoverSessionLifecycleState.Active, default));
    }

    [Test] public void F03_FreshKnownBothHoldLostDuringTransferLatches()
    {
        Assert.AreEqual(ManualHandoverFailureState.Latched,
            ManualHandoverFailureLatchContract.Advance(
                ManualHandoverFailureState.Clear, Evidence(), out var reason));
        Assert.AreEqual(ManualHandoverFailureReason.BothHoldsLostDuringTransfer, reason);
    }

    [Test] public void F04_FreshKnownReceiverHoldLostAfterReleaseLatches()
    {
        Assert.AreEqual(ManualHandoverFailureState.Latched,
            ManualHandoverFailureLatchContract.Advance(
                ManualHandoverFailureState.Clear,
                Evidence(TaskPhase.Released, giver: false, receiver: false), out var reason));
        Assert.AreEqual(ManualHandoverFailureReason.ReceiverHoldLostAfterRelease, reason);
    }

    [Test] public void F05_UnknownOrMissingIdentityNeverLatches()
    {
        PairSemanticState unknown = Pair(SharedMRParticipantId.User2, false);
        unknown.valid = false;
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(receiverPair: unknown)));
        unknown.valid = true;
        unknown.canonical_held_key = null;
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(receiverPair: unknown)));
    }

    [Test] public void F06_StaleNeverLatches()
    {
        PairSemanticState stale = Pair(SharedMRParticipantId.User1, false);
        stale.stale = true;
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(giverPair: stale)));
        stale.stale = false;
        stale.receive_time = 49L;
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(giverPair: stale)));
    }

    [Test] public void F07_DisconnectNeverLatches()
    {
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(connected: false)));
    }

    [Test] public void F08_AuthorityDiscontinuityNeverLatches()
    {
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(continuous: false)));
        PairSemanticState old = Pair(SharedMRParticipantId.User1, false);
        old.receive_time = 20L;
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(giverPair: old)));
    }

    [Test] public void F09_LatchedDoesNotClearInsideSameSession()
    {
        Assert.AreEqual(ManualHandoverFailureState.Latched,
            Advance(Evidence(giver: true, receiver: true), ManualHandoverFailureState.Latched));
    }

    [Test] public void F10_NewSessionDoesNotCarryOldFailure()
    {
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            ManualHandoverFailureLatchContract.BeginSession(
                ManualHandoverSessionLifecycleState.Active, Session("coordination-b")));
    }

    [Test] public void F11_RetiredOrReplayedEvidenceCannotChangeFailure()
    {
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(lifecycle: ManualHandoverSessionLifecycleState.Retired)));
        PairSemanticState replay = Pair(SharedMRParticipantId.User1, false);
        replay.receive_time = 10L;
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(giverPair: replay)));
    }

    [Test] public void ReleasedReceiverLossNeedsOnlyReceiverFreshEvidence()
    {
        PairSemanticState staleGiver = Pair(SharedMRParticipantId.User1, false);
        staleGiver.stale = true;
        Assert.AreEqual(ManualHandoverFailureState.Latched,
            Advance(Evidence(TaskPhase.Released, giverPair: staleGiver)));
    }

    [Test] public void PhysicalHoldLossWithWrongObjectOwnerDoesNotLatch()
    {
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(TaskPhase.Transfer, ownerId: 20)));
        Assert.AreEqual(ManualHandoverFailureState.Clear,
            Advance(Evidence(TaskPhase.Released, ownerId: 10)));
    }
}
#endif
