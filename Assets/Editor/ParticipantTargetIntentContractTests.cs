#if UNITY_EDITOR
using System;
using NUnit.Framework;
using UnityEngine;

public sealed class ParticipantTargetIntentContractTests
{
    private static readonly CanonicalBottleIdentity KeyA =
        new CanonicalBottleIdentity("tracker-a", "session-a", ulong.MaxValue);

    private sealed class RecordingSink : IParticipantTargetIntentSink
    {
        public bool Accept = true;
        public int Calls;
        public string Topic;
        public ParticipantTargetIntentData Last;

        public bool TryEmit(string topic, ParticipantTargetIntentData intent, out string reason)
        {
            Calls++;
            Topic = topic;
            Last = intent;
            reason = Accept ? "Accepted" : "TransportUnavailable";
            return Accept;
        }
    }

    private static bool Build(
        SharedMRParticipantId participant, bool selected,
        CanonicalBottleIdentity? key, out ParticipantTargetIntentData intent)
    {
        return ParticipantTargetIntentBuilder.TryBuild(
            participant, "unity-user-1", Guid.NewGuid().ToString("D"),
            0UL, "unity_stopwatch/test", 12UL, selected, key,
            out intent, out _);
    }

    [Test]
    public void U01_U02_U03_U21_ParticipantAndTopicUseExistingMapping()
    {
        Assert.IsTrue(ParticipantTargetIntentBuilder.TryResolveTopic(
            SharedMRParticipantId.User1, out string user1Topic, out _));
        Assert.AreEqual("/share/toi/user_1/participant_target_intent", user1Topic);
        Assert.IsTrue(ParticipantTargetIntentBuilder.TryResolveTopic(
            SharedMRParticipantId.User2, out string user2Topic, out _));
        Assert.AreEqual("/share/toi/user_2/participant_target_intent", user2Topic);
        Assert.IsFalse(ParticipantTargetIntentBuilder.TryResolveTopic(
            SharedMRParticipantId.Unassigned, out _, out _));
        Assert.IsFalse(Build(SharedMRParticipantId.Unassigned, true, KeyA, out _));
    }

    [Test]
    public void U08_U09_U10_U14_U15_SelectedKeyIsExactAndClearIsExplicit()
    {
        Assert.IsTrue(Build(SharedMRParticipantId.User1, true, KeyA,
            out ParticipantTargetIntentData selected));
        Assert.IsTrue(selected.Selected);
        Assert.AreEqual("tracker-a", selected.SourceId);
        Assert.AreEqual("session-a", selected.SessionId);
        Assert.AreEqual(ulong.MaxValue, selected.ObjectId);
        Assert.IsFalse(Build(SharedMRParticipantId.User1, true, null, out _));

        Assert.IsTrue(Build(SharedMRParticipantId.User1, false, null,
            out ParticipantTargetIntentData cleared));
        Assert.IsFalse(cleared.Selected);
        Assert.AreEqual(string.Empty, cleared.SourceId);
        Assert.AreEqual(string.Empty, cleared.SessionId);
        Assert.AreEqual(0UL, cleared.ObjectId);
        Assert.IsFalse(Build(SharedMRParticipantId.User1, false, KeyA, out _));

        CanonicalBottleIdentity otherSource =
            new CanonicalBottleIdentity("tracker-b", "session-a", ulong.MaxValue);
        CanonicalBottleIdentity otherSession =
            new CanonicalBottleIdentity("tracker-a", "session-b", ulong.MaxValue);
        Assert.AreNotEqual(KeyA, otherSource);
        Assert.AreNotEqual(KeyA, otherSession);
        Assert.IsTrue(Build(SharedMRParticipantId.User1, true, otherSource,
            out ParticipantTargetIntentData sourceIntent));
        Assert.AreEqual("tracker-b", sourceIntent.SourceId);
        Assert.IsTrue(Build(SharedMRParticipantId.User1, true, otherSession,
            out ParticipantTargetIntentData sessionIntent));
        Assert.AreEqual("session-b", sessionIntent.SessionId);
    }

    [Test]
    public void U04_U05_U07_U16_U17_U18_U19_U20_SessionSequenceAndClock()
    {
        var session = new ParticipantTargetIntentSession();
        Assert.IsTrue(Guid.TryParse(session.InputSession, out _));
        Assert.AreEqual("unity_stopwatch/" + session.InputSession, session.ClockDomain);
        Assert.AreNotEqual(session.InputSession,
            new ParticipantTargetIntentSession().InputSession);
        string lifetimeSession = session.InputSession;

        Assert.IsTrue(session.TryGetNext(out ulong first, out ulong firstTime));
        Assert.AreEqual(0UL, first);
        Assert.IsTrue(session.TryGetNext(out ulong retry, out _));
        Assert.AreEqual(0UL, retry);
        session.RecordEmitted(first, firstTime);
        Assert.IsTrue(session.TryGetNext(out ulong second, out ulong secondTime));
        Assert.AreEqual(1UL, second);
        Assert.GreaterOrEqual(secondTime, firstTime);
        Assert.AreEqual(lifetimeSession, session.InputSession);
        session.RecordEmitted(second, secondTime);
        Assert.AreEqual(2UL, session.NextSequence);
    }

    [Test]
    public void U06_U22_U27_U28_FailedSelectionDoesNotEmitOrClearAndClearAdvances()
    {
        var sink = new RecordingSink();
        var session = new ParticipantTargetIntentSession();
        var dispatcher = new ParticipantTargetIntentDispatcher(
            SharedMRParticipantId.User1, "unity-user-1", session, sink);

        Assert.IsFalse(dispatcher.TrySelect(null, out _, out _));
        Assert.AreEqual(0, sink.Calls);
        Assert.AreEqual(0UL, session.NextSequence);
        Assert.IsTrue(dispatcher.TryClear(out ParticipantTargetIntentData clear,
            out string reason), reason);
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(1UL, session.NextSequence);
        Assert.IsFalse(clear.Selected);
        Assert.AreEqual("user_1", clear.ParticipantId);
        Assert.AreEqual("/share/toi/user_1/participant_target_intent", sink.Topic);

        Assert.IsFalse(dispatcher.TrySelect(null, out _, out _));
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(1UL, session.NextSequence);
        Assert.IsFalse(sink.Last.Selected);

        Assert.IsTrue(dispatcher.TryClear(out ParticipantTargetIntentData secondClear,
            out reason), reason);
        Assert.AreEqual(1UL, secondClear.InputSequence);
        Assert.AreEqual(2UL, session.NextSequence);

        sink.Accept = false;
        Assert.IsFalse(dispatcher.TryClear(out _, out _));
        Assert.AreEqual(2UL, session.NextSequence);
    }

    [Test]
    public void U23_U24_DefaultComponentCannotPublish()
    {
        GameObject host = new GameObject("ParticipantTargetIntentContractTest");
        try
        {
            ParticipantTargetIntentPublisher publisher =
                host.AddComponent<ParticipantTargetIntentPublisher>();
            var sink = new RecordingSink();
            publisher.SetOfflineSink(sink);
            Assert.IsFalse(publisher.PublisherEnabled);
            Assert.IsFalse(publisher.TryClear(out string reason));
            Assert.AreEqual("PublisherDisabled", reason);
            Assert.AreEqual(0, sink.Calls);
            Assert.AreEqual(0UL, publisher.NextSequence);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(host);
        }
    }

    [Test]
    public void U25_U26_SelectedGameObjectBindingIsExactAndNeverUsesAnotherObject()
    {
        GameObject selected = new GameObject("ParticipantTargetSelectedBottle");
        GameObject other = new GameObject("ParticipantTargetOtherBottle");
        try
        {
            var observation = new CanonicalBottleObservation(
                KeyA, CanonicalBottleLifecycle.Observed,
                new CanonicalBottleObservationMetadata(
                    5UL, 12, 34U, "ros_time", "camera/frame"));
            CanonicalBottleBinding binding = selected.AddComponent<CanonicalBottleBinding>();
            Assert.IsTrue(binding.TryApplyObservation(observation, out _, out _));

            Assert.IsTrue(ParticipantTargetIdentityResolver.TryResolveFromSelectedGameObject(
                selected, out CanonicalBottleObservation retrieved, out string reason), reason);
            Assert.AreEqual(KeyA, retrieved.Identity);
            Assert.IsFalse(ParticipantTargetIdentityResolver.TryResolveFromSelectedGameObject(
                other, out _, out _));

            var lost = new CanonicalBottleObservation(
                KeyA, CanonicalBottleLifecycle.Lost,
                new CanonicalBottleObservationMetadata(
                    6UL, 13, 0U, "ros_time", "camera/frame"));
            Assert.IsTrue(binding.TryApplyObservation(lost, out _, out _));
            Assert.IsFalse(ParticipantTargetIdentityResolver.TryResolveFromSelectedGameObject(
                selected, out _, out string staleReason));
            Assert.AreEqual("CanonicalIdentityStale", staleReason);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(selected);
            UnityEngine.Object.DestroyImmediate(other);
            CanonicalBottleBinding.ClearRegistryForTests();
        }
    }
}
#endif
