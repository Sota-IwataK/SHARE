#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using NUnit.Framework;
using RosMessageTypes.ShareSemanticInterfaces;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEngine.XR.Interaction.Toolkit;
using MixedReality.Toolkit.SpatialManipulation;
using UnityEngine;

public sealed class ObjectInteractionEvidencePublisherTests
{
    private const string Topic1 = "/share/users/user_1/bottle_interaction_evidence";
    private const string Topic2 = "/share/users/user_2/bottle_interaction_evidence";
    private static readonly CanonicalBottleIdentity Key =
        new CanonicalBottleIdentity("tracker-a", "session-a", ulong.MaxValue);

    private sealed class FakeClock : IObjectInteractionClock
    {
        public ulong Now;
        public bool Valid = true;
        public bool TryGetTimestampNs(out ulong timestampNs)
        {
            timestampNs = Now;
            return Valid;
        }
    }

    private sealed class RecordingSink : IObjectInteractionEvidenceSink
    {
        public readonly List<ObjectInteractionEvidenceData> Evidence =
            new List<ObjectInteractionEvidenceData>();
        public readonly List<string> Topics = new List<string>();
        public bool Accept = true;
        public bool TryEmit(string topic, ObjectInteractionEvidenceData evidence,
            out string reason)
        {
            Topics.Add(topic);
            Evidence.Add(evidence);
            reason = Accept ? "Accepted" : "TransportFailed";
            return Accept;
        }
    }

    private sealed class RecordingWire : IObjectInteractionWireTransport
    {
        public readonly List<ParticipantBottleInteractionEvidenceMsg> Messages =
            new List<ParticipantBottleInteractionEvidenceMsg>();
        public bool TryPublish(string topic, ParticipantBottleInteractionEvidenceMsg message,
            out string reason)
        {
            Messages.Add(message);
            reason = "Queued";
            return true;
        }
    }

    private sealed class RecordingRosClient : IObjectInteractionRosClient
    {
        public readonly List<string> Calls = new List<string>();
        public readonly List<ParticipantBottleInteractionEvidenceMsg> Messages =
            new List<ParticipantBottleInteractionEvidenceMsg>();
        public bool Available = true;
        public bool FailRegister;
        public bool FailPublish;

        public bool TryPrepare(out string reason)
        {
            reason = Available ? "Ready" : "Disconnected";
            return Available;
        }

        public void RegisterPublisher(string topic, int queueSize, bool latch)
        {
            Calls.Add("Register:" + topic);
            Assert.AreEqual(64, queueSize);
            Assert.IsFalse(latch);
            if (FailRegister)
                throw new InvalidOperationException("Registration failed");
        }

        public void Publish(string topic, ParticipantBottleInteractionEvidenceMsg message)
        {
            Calls.Add("Publish:" + topic);
            if (FailPublish)
                throw new InvalidOperationException("Publish failed");
            Messages.Add(message);
        }
    }

    private static RosTcpObjectInteractionEvidenceSink TypedSink(RecordingRosClient client)
    {
        return new RosTcpObjectInteractionEvidenceSink(
            new RosTcpObjectInteractionEvidenceTransport(client));
    }

    [Test]
    public void T_TRANS_01_FirstPublishRegistersThenPublishes()
    {
        var client = new RecordingRosClient();
        Assert.IsTrue(TypedSink(client).TryEmit(Topic1, Data(), out string reason), reason);
        CollectionAssert.AreEqual(new[] { "Register:" + Topic1, "Publish:" + Topic1 },
            client.Calls);
        Assert.AreEqual(1, client.Messages.Count);
    }

    [Test]
    public void T_TRANS_02_ImmediateEnterExitKeepsBothOrderedMessages()
    {
        var client = new RecordingRosClient();
        var session = new ObjectInteractionWriterSession(SharedMRParticipantId.User1,
            "quest_writer", new FakeClock { Now = 100UL });
        var dispatcher = new ObjectInteractionEvidenceDispatcher(
            SharedMRParticipantId.User1, session, TypedSink(client));
        var selection = new ObjectInteractionSelectionState();
        object hand = new object();
        Assert.IsTrue(selection.Enter(hand));
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.True, out _, out _));
        Assert.AreEqual(ObjectInteractionTruth.False, selection.Exit(hand));
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.False, out _, out _));
        CollectionAssert.AreEqual(new byte[] { 2, 1 },
            client.Messages.Select(m => m.interaction_state));
        CollectionAssert.AreEqual(new[] { 1UL, 2UL }, client.Messages.Select(m => m.sequence));
        Assert.AreEqual(101UL, client.Messages[1].source_timestamp_ns);
    }

    [Test]
    public void T_TRANS_03_FirstEventRequiresNoElapsedWaitOrRetry()
    {
        var client = new RecordingRosClient();
        var sink = TypedSink(client);
        Assert.IsTrue(sink.TryEmit(Topic1, Data(), out string reason), reason);
        Assert.AreEqual("RosPublishQueued", reason);
        Assert.AreEqual(ParticipantBottleInteractionEvidenceMsg.TRUE,
            client.Messages.Single().interaction_state);
    }

    [Test]
    public void T_TRANS_04_SameTopicDoesNotReregisterAfterPublishFailure()
    {
        var client = new RecordingRosClient();
        var sink = TypedSink(client);
        Assert.IsTrue(sink.TryEmit(Topic1, Data(), out _));
        client.FailPublish = true;
        Assert.IsFalse(sink.TryEmit(Topic1, Data(sequence: 2UL), out _));
        client.FailPublish = false;
        Assert.IsTrue(sink.TryEmit(Topic1, Data(sequence: 3UL), out _));
        Assert.AreEqual(1, client.Calls.Count(c => c.StartsWith("Register:")));
        Assert.AreEqual(3, client.Calls.Count(c => c.StartsWith("Publish:")));
    }

    [Test]
    public void T_TRANS_05_TopicsAndPublisherLifetimesAreIsolated()
    {
        var user1 = new RecordingRosClient();
        var user2 = new RecordingRosClient();
        var sink1 = TypedSink(user1);
        var sink2 = TypedSink(user2);
        Assert.IsTrue(sink1.TryEmit(Topic1, Data(), out _));
        Assert.IsTrue(sink2.TryEmit(Topic2, Data(participant: "user_2"), out _));
        Assert.IsFalse(sink1.TryEmit(Topic2, Data(), out _));
        Assert.IsFalse(sink2.TryEmit(Topic1, Data(participant: "user_2"), out _));
        Assert.IsFalse(sink1.TryEmit(Topic2, Data(participant: "user_2"), out _));
        Assert.AreEqual(2, user1.Calls.Count);
        Assert.AreEqual(2, user2.Calls.Count);
        Assert.AreEqual("user_1", user1.Messages.Single().participant_id);
        Assert.AreEqual("user_2", user2.Messages.Single().participant_id);
    }

    [Test]
    public void T_TRANS_06_RegistrationAndConnectionFailureConsumeSequence()
    {
        var client = new RecordingRosClient { FailRegister = true };
        var clock = new FakeClock { Now = 100UL };
        var session = new ObjectInteractionWriterSession(SharedMRParticipantId.User1,
            "quest_writer", clock);
        var dispatcher = new ObjectInteractionEvidenceDispatcher(
            SharedMRParticipantId.User1, session, TypedSink(client));
        Assert.IsFalse(dispatcher.TryEmit(Key, ObjectInteractionTruth.True, out _, out _));
        client.FailRegister = false;
        client.Available = false;
        clock.Now = 110UL;
        Assert.IsFalse(dispatcher.TryEmit(Key, ObjectInteractionTruth.False, out _, out _));
        client.Available = true;
        client.FailPublish = true;
        clock.Now = 120UL;
        Assert.IsFalse(dispatcher.TryEmit(Key, ObjectInteractionTruth.False, out _, out _));
        client.FailPublish = false;
        clock.Now = 130UL;
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.Unknown,
            out _, out string reason), reason);
        Assert.AreEqual(4UL, client.Messages.Single().sequence);
        Assert.AreEqual(5UL, session.NextSequence);
        Assert.AreEqual(2, client.Calls.Count(c => c.StartsWith("Register:")));
    }

    [Test]
    public void T_TRANS_07_FalsePublishCannotMutateQueuedTrue()
    {
        var client = new RecordingRosClient();
        var sink = TypedSink(client);
        Assert.IsTrue(sink.TryEmit(Topic1, Data(), out _));
        ParticipantBottleInteractionEvidenceMsg first = client.Messages.Single();
        Assert.IsTrue(sink.TryEmit(Topic1,
            Data(state: ObjectInteractionTruth.False, sequence: 2UL, timestamp: 200UL), out _));
        Assert.AreNotSame(first, client.Messages[1]);
        Assert.AreEqual(2, first.interaction_state);
        Assert.AreEqual(1UL, first.sequence);
        Assert.AreEqual(100UL, first.source_timestamp_ns);
        Assert.AreEqual(Key.ObjectId, first.object_id);
        Assert.AreEqual(1, client.Messages[1].interaction_state);
    }

    [TestCase(0f)]
    [TestCase(-1f)]
    [TestCase(0.249f)]
    [TestCase(float.NaN)]
    [TestCase(float.PositiveInfinity)]
    [TestCase(float.NegativeInfinity)]
    public void HeartbeatInvalidIntervalNeverSchedules(float invalid)
    {
        var schedule = new ObjectInteractionHeartbeatSchedule();
        schedule.Reset(0d, 1f);
        Assert.IsFalse(schedule.TryConsumeDue(10d, invalid, true));
        Assert.IsTrue(double.IsPositiveInfinity(schedule.NextAt));
        Assert.IsFalse(schedule.TryConsumeDue(1000d, invalid, true));
    }

    [Test]
    public void HeartbeatInvalidToValidRestartsFromCurrentTime()
    {
        var schedule = new ObjectInteractionHeartbeatSchedule();
        schedule.Reset(0d, 1f);
        Assert.IsFalse(schedule.TryConsumeDue(20d, 0f, true));
        Assert.IsFalse(schedule.TryConsumeDue(40d, 1f, true));
        Assert.AreEqual(41d, schedule.NextAt);
        Assert.IsFalse(schedule.TryConsumeDue(40.9d, 1f, true));
        Assert.IsTrue(schedule.TryConsumeDue(41d, 1f, true));
        Assert.IsFalse(schedule.TryConsumeDue(41d, 1f, true));
    }

    [Test]
    public void HeartbeatStopsAfterFalseOrUnknownAndNeverCatchesUpInLoop()
    {
        var schedule = new ObjectInteractionHeartbeatSchedule();
        var selection = new ObjectInteractionSelectionState();
        object hand = new object();
        selection.Enter(hand);
        schedule.Reset(0d, 0.25f);
        Assert.IsTrue(schedule.TryConsumeDue(100d, 0.25f, selection.Count > 0));
        Assert.IsFalse(schedule.TryConsumeDue(100d, 0.25f, selection.Count > 0));
        Assert.AreEqual(ObjectInteractionTruth.False, selection.Exit(hand));
        Assert.IsFalse(schedule.TryConsumeDue(200d, 0.25f, selection.Count > 0));
        selection.Enter(hand);
        Assert.IsFalse(schedule.TryConsumeDue(300d, 0.25f, selection.Count > 0));
        Assert.IsTrue(selection.Invalidate());
        Assert.IsFalse(schedule.TryConsumeDue(400d, 0.25f, selection.Count > 0));
    }

    private static ObjectInteractionEvidenceData Data(string participant = "user_1",
        ObjectInteractionTruth state = ObjectInteractionTruth.True,
        ObjectInteractionSource source = ObjectInteractionSource.MrtkSelection,
        ulong sequence = 1UL, ulong timestamp = 100UL)
    {
        const string session = "550e8400-e29b-41d4-a716-446655440000";
        return new ObjectInteractionEvidenceData(participant, "quest_writer", session,
            sequence, "unity_stopwatch/" + session, timestamp, Key, state, source);
    }

    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static ObjectInteractionWriterSession SeedKnownRelation(
        ObjectInteractionEvidencePublisher producer, NetworkedSharedSceneObject target,
        SharedMRParticipantId participant, RecordingSink sink)
    {
        var session = new ObjectInteractionWriterSession(participant,
            "quest_writer", new FakeClock { Now = 100UL });
        Type type = typeof(ObjectInteractionEvidencePublisher);
        type.GetField("session", PrivateInstance).SetValue(producer, session);
        type.GetField("dispatcher", PrivateInstance).SetValue(producer,
            new ObjectInteractionEvidenceDispatcher(participant, session, sink));
        type.GetField("boundParticipant", PrivateInstance).SetValue(producer, participant);
        type.GetField("logStateChanges", PrivateInstance).SetValue(producer, false);
        Type relationType = type.GetNestedType("ActiveRelation", BindingFlags.NonPublic);
        object relation = Activator.CreateInstance(relationType, true);
        relationType.GetField("Target").SetValue(relation, target);
        relationType.GetField("Identity").SetValue(relation, Key);
        ((ObjectInteractionSelectionState)relationType.GetField("Selection")
            .GetValue(relation)).Enter(new object());
        ((IDictionary)type.GetField("activeRelations", PrivateInstance).GetValue(producer))
            .Add(UnityObjectIdentity.LocalId(target), relation);
        return session;
    }

    // Supply facts at the authority boundary to the actual production lifecycle method.
    // This exercises cache/session retirement without pretending to run Fusion in EditMode.
    private static bool CheckWriterBinding(ObjectInteractionEvidencePublisher producer,
        bool writerEligible, SharedMRParticipantId currentParticipant, bool bindingValid)
    {
        return (bool)typeof(ObjectInteractionEvidencePublisher).GetMethod(
            "EnsureBoundWriterBinding", PrivateInstance).Invoke(producer,
                new object[] { writerEligible, currentParticipant, bindingValid });
    }

    [Test]
    public void ParticipantSwitchRetiresOldCacheWithoutOldUnknownAndRestartsSession()
    {
        var host = new GameObject("offline publisher");
        var bottle = new GameObject("prior verified Bottle");
        try
        {
            var producer = host.AddComponent<ObjectInteractionEvidencePublisher>();
            var target = bottle.AddComponent<NetworkedSharedSceneObject>();
            var sink = new RecordingSink();
            ObjectInteractionWriterSession old = SeedKnownRelation(
                producer, target, SharedMRParticipantId.User1, sink);
            var oldDispatcher = (ObjectInteractionEvidenceDispatcher)
                typeof(ObjectInteractionEvidencePublisher).GetField("dispatcher", PrivateInstance)
                    .GetValue(producer);
            Assert.IsTrue(oldDispatcher.TryEmit(Key, ObjectInteractionTruth.True, out _, out _));
            // Even eligible B authority and an otherwise valid binding cannot emit for A.
            Assert.IsFalse(CheckWriterBinding(producer, true, SharedMRParticipantId.User2, true));
            Assert.AreEqual(0, producer.ActiveRelationCount);
            Assert.AreEqual(string.Empty, producer.WriterSession);
            typeof(ObjectInteractionEvidencePublisher).GetMethod("TickHeartbeat", PrivateInstance)
                .Invoke(producer, new object[] { 1000d });
            Assert.AreEqual(1, sink.Evidence.Count);
            Assert.AreEqual(2UL, old.NextSequence);

            ObjectInteractionWriterSession next = SeedKnownRelation(
                producer, target, SharedMRParticipantId.User2, sink);
            var nextDispatcher = (ObjectInteractionEvidenceDispatcher)
                typeof(ObjectInteractionEvidencePublisher).GetField("dispatcher", PrivateInstance)
                    .GetValue(producer);
            Assert.IsTrue(nextDispatcher.TryEmit(Key, ObjectInteractionTruth.True, out _, out _));
            Assert.AreNotEqual(old.WriterSession, next.WriterSession);
            Assert.AreNotEqual(old.ClockDomain, next.ClockDomain);
            Assert.AreEqual(1UL, sink.Evidence[1].Sequence);
            Assert.AreEqual("user_2", sink.Evidence[1].ParticipantId);
            CollectionAssert.AreEqual(new[] { Topic1, Topic2 }, sink.Topics);
            Assert.IsTrue(sink.Evidence.All(e => e.State == ObjectInteractionTruth.True));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(host);
            UnityEngine.Object.DestroyImmediate(bottle);
        }
    }

    [Test]
    public void ExitCallbackAfterAuthorityLossClearsSessionWithoutSendingOldUnknown()
    {
        var host = new GameObject("unspawned publisher without authority");
        var bottle = new GameObject("prior verified Bottle");
        try
        {
            var producer = host.AddComponent<ObjectInteractionEvidencePublisher>();
            var target = bottle.AddComponent<NetworkedSharedSceneObject>();
            var sink = new RecordingSink();
            SeedKnownRelation(producer, target, SharedMRParticipantId.User1, sink);
            typeof(ObjectInteractionEvidencePublisher).GetMethod("OnSelectionExited", PrivateInstance)
                .Invoke(producer, new object[] { target, null });
            Assert.AreEqual(0, sink.Evidence.Count);
            Assert.AreEqual(0, producer.ActiveRelationCount);
            Assert.AreEqual(string.Empty, producer.WriterSession);
            Assert.AreEqual(0UL, producer.NextSequence);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(host);
            UnityEngine.Object.DestroyImmediate(bottle);
        }
    }

    [Test]
    public void SameParticipantBindingLossEmitsUnknownOnceAndStopsHeartbeat()
    {
        var host = new GameObject("offline publisher");
        var bottle = new GameObject("prior verified Bottle");
        try
        {
            var producer = host.AddComponent<ObjectInteractionEvidencePublisher>();
            var target = bottle.AddComponent<NetworkedSharedSceneObject>();
            var sink = new RecordingSink();
            SeedKnownRelation(producer, target, SharedMRParticipantId.User1, sink);
            Assert.IsFalse(CheckWriterBinding(producer, true, SharedMRParticipantId.User1, false));
            Assert.IsFalse(CheckWriterBinding(producer, true, SharedMRParticipantId.User1, false));
            typeof(ObjectInteractionEvidencePublisher).GetMethod("TickHeartbeat", PrivateInstance)
                .Invoke(producer, new object[] { 1000d });
            Assert.AreEqual(0, producer.ActiveRelationCount);
            Assert.AreEqual(ObjectInteractionTruth.Unknown, sink.Evidence.Single().State);
            Assert.AreEqual(Key, sink.Evidence.Single().Identity);
            Assert.AreEqual(1UL, sink.Evidence.Single().Sequence);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(host);
            UnityEngine.Object.DestroyImmediate(bottle);
        }
    }

    [TestCase(SharedMRParticipantId.User1, Topic1)]
    [TestCase(SharedMRParticipantId.User2, Topic2)]
    public void LocalParticipantAuthorityAndExactTopic(SharedMRParticipantId participant,
        string expectedTopic)
    {
        Assert.IsTrue(ObjectInteractionEvidenceContract.CanPublish(true, true, participant,
            ShareDeviceType.QuestStandalone, SharedUserRole.ManipulatorOperator,
            SharedMRRobotTarget.Amir));
        Assert.IsTrue(ObjectInteractionEvidenceContract.TryTopic(participant, out string topic));
        Assert.AreEqual(expectedTopic, topic);
        Assert.IsFalse(ObjectInteractionEvidenceContract.CanPublish(false, true, participant,
            ShareDeviceType.QuestStandalone, SharedUserRole.ManipulatorOperator,
            SharedMRRobotTarget.Amir));
    }

    [Test]
    public void RemoteUnknownAndSupervisorCannotPublish()
    {
        Assert.IsFalse(ObjectInteractionEvidenceContract.CanPublish(false, true,
            SharedMRParticipantId.User1, ShareDeviceType.QuestStandalone,
            SharedUserRole.ManipulatorOperator, SharedMRRobotTarget.Amir));
        Assert.IsFalse(ObjectInteractionEvidenceContract.CanPublish(true, false,
            SharedMRParticipantId.User1, ShareDeviceType.QuestStandalone,
            SharedUserRole.ManipulatorOperator, SharedMRRobotTarget.Amir));
        Assert.IsFalse(ObjectInteractionEvidenceContract.CanPublish(true, true,
            SharedMRParticipantId.Unassigned, ShareDeviceType.QuestStandalone,
            SharedUserRole.ManipulatorOperator, SharedMRRobotTarget.Amir));
        Assert.IsFalse(ObjectInteractionEvidenceContract.CanPublish(true, true,
            SharedMRParticipantId.User1, ShareDeviceType.QuestStandalone,
            SharedUserRole.Supervisor, SharedMRRobotTarget.Amir));
    }

    [Test]
    public void OnlyInteractorWithinLocalXrOriginHasProvenance()
    {
        var localRoot = new GameObject("local XR Origin");
        var remoteRoot = new GameObject("remote XR Origin");
        var localHead = new GameObject("local HMD");
        var localHand = new GameObject("local hand interactor");
        var remoteHand = new GameObject("remote hand interactor");
        try
        {
            XROrigin localOrigin = localRoot.AddComponent<XROrigin>();
            localOrigin.Origin = localRoot;
            XROrigin remoteOrigin = remoteRoot.AddComponent<XROrigin>();
            remoteOrigin.Origin = remoteRoot;
            localHead.transform.SetParent(localRoot.transform);
            localHand.transform.SetParent(localRoot.transform);
            remoteHand.transform.SetParent(remoteRoot.transform);
            Assert.IsTrue(ObjectInteractionEvidenceContract.IsLocalInteractorTransform(
                localHand.transform, localHead.transform, localOrigin));
            Assert.IsFalse(ObjectInteractionEvidenceContract.IsLocalInteractorTransform(
                remoteHand.transform, localHead.transform, localOrigin));
            Assert.IsFalse(ObjectInteractionEvidenceContract.IsLocalInteractorTransform(
                null, localHead.transform, localOrigin));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(localRoot);
            UnityEngine.Object.DestroyImmediate(remoteRoot);
        }
    }

    [Test]
    public void ExactBindingRejectsNumericTagNameAndRetiredState()
    {
        var selected = new GameObject("selected");
        var child = new GameObject("child");
        var numericOnly = new GameObject("tracker-a");
        try
        {
            child.transform.SetParent(selected.transform);
            numericOnly.tag = "Untagged";
            var observation = new CanonicalBottleObservation(Key,
                CanonicalBottleLifecycle.Observed,
                new CanonicalBottleObservationMetadata(1UL, 1, 0U, "ros_time", "camera"));
            CanonicalBottleBinding binding = selected.AddComponent<CanonicalBottleBinding>();
            Assert.IsTrue(binding.TryApplyObservation(observation, out _, out _));
            Assert.IsTrue(ParticipantTargetIdentityResolver.TryResolveFromSelectedGameObject(
                selected, out CanonicalBottleObservation resolved, out _));
            Assert.AreEqual(Key, resolved.Identity);
            Assert.IsFalse(ParticipantTargetIdentityResolver.TryResolveFromSelectedGameObject(
                child, out _, out _));
            Assert.IsFalse(ParticipantTargetIdentityResolver.TryResolveFromSelectedGameObject(
                numericOnly, out _, out _));
            var lost = new CanonicalBottleObservation(Key, CanonicalBottleLifecycle.Lost,
                new CanonicalBottleObservationMetadata(2UL, 2, 0U, "ros_time", "camera"));
            Assert.IsTrue(binding.TryApplyObservation(lost, out _, out _));
            Assert.IsFalse(ParticipantTargetIdentityResolver.TryResolveFromSelectedGameObject(
                selected, out _, out _));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(selected);
            UnityEngine.Object.DestroyImmediate(numericOnly);
            CanonicalBottleBinding.ClearRegistryForTests();
        }
    }

    [Test]
    public void EnterExitUnknownAndHeartbeatAreDistinctAttempts()
    {
        var clock = new FakeClock { Now = 100UL };
        var sink = new RecordingSink();
        var session = new ObjectInteractionWriterSession(SharedMRParticipantId.User1,
            "quest_writer", clock);
        var dispatcher = new ObjectInteractionEvidenceDispatcher(
            SharedMRParticipantId.User1, session, sink);
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.True, out _, out _));
        clock.Now = 110UL;
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.True, out _, out _));
        clock.Now = 120UL;
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.False, out _, out _));
        clock.Now = 130UL;
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.Unknown, out _, out _));
        CollectionAssert.AreEqual(new[] { ObjectInteractionTruth.True, ObjectInteractionTruth.True,
            ObjectInteractionTruth.False, ObjectInteractionTruth.Unknown },
            sink.Evidence.Select(e => e.State).ToArray());
        CollectionAssert.AreEqual(new[] { 1UL, 2UL, 3UL, 4UL },
            sink.Evidence.Select(e => e.Sequence).ToArray());
        Assert.IsTrue(sink.Evidence.All(e => e.Identity == Key && e.Source ==
            ObjectInteractionSource.MrtkSelection));
    }

    [Test]
    public void SelectionLifecycleDeduplicatesCallbacksAndRequiresLastLocalExit()
    {
        var state = new ObjectInteractionSelectionState();
        object left = new object();
        object right = new object();
        Assert.IsTrue(state.Enter(left));
        Assert.IsFalse(state.Enter(left));
        Assert.IsFalse(state.Enter(right));
        Assert.AreEqual(2, state.Count);
        Assert.IsNull(state.Exit(left));
        Assert.AreEqual(ObjectInteractionTruth.False, state.Exit(right));
        Assert.AreEqual(0, state.Count);
    }

    [Test]
    public void MissingExitAndUnknownInteractorAreUnknownRatherThanFalse()
    {
        var state = new ObjectInteractionSelectionState();
        object local = new object();
        Assert.IsTrue(state.Enter(local));
        Assert.AreEqual(ObjectInteractionTruth.Unknown, state.Exit(new object()));
        Assert.IsTrue(state.Invalidate());
        Assert.AreEqual(0, state.Count);
        Assert.IsFalse(state.Invalidate());
    }

    [Test]
    public void TransportFailureConsumesSequenceAndNeverMutatesEarlierPayload()
    {
        var clock = new FakeClock { Now = 10UL };
        var sink = new RecordingSink();
        var session = new ObjectInteractionWriterSession(SharedMRParticipantId.User1,
            "quest_writer", clock);
        var dispatcher = new ObjectInteractionEvidenceDispatcher(
            SharedMRParticipantId.User1, session, sink);
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.True,
            out ObjectInteractionEvidenceData first, out _));
        sink.Accept = false;
        clock.Now = 20UL;
        Assert.IsFalse(dispatcher.TryEmit(Key, ObjectInteractionTruth.False, out _, out _));
        sink.Accept = true;
        clock.Now = 30UL;
        Assert.IsTrue(dispatcher.TryEmit(Key, ObjectInteractionTruth.Unknown,
            out ObjectInteractionEvidenceData third, out _));
        Assert.AreEqual(1UL, first.Sequence);
        Assert.AreEqual(ObjectInteractionTruth.True, first.State);
        Assert.AreEqual(3UL, third.Sequence);
        Assert.AreEqual(4UL, session.NextSequence);
    }

    [Test]
    public void MonotonicTimestampCannotReuseValueAndClockFailureConsumesAttempt()
    {
        var clock = new FakeClock { Now = 7UL };
        var session = new ObjectInteractionWriterSession(SharedMRParticipantId.User1,
            "quest_writer", clock);
        Assert.IsTrue(session.TryConsume(out ulong firstSeq, out ulong firstTime));
        Assert.IsTrue(session.TryConsume(out ulong secondSeq, out ulong secondTime));
        Assert.AreEqual(1UL, firstSeq);
        Assert.AreEqual(2UL, secondSeq);
        Assert.AreEqual(7UL, firstTime);
        Assert.AreEqual(8UL, secondTime);
        clock.Valid = false;
        Assert.IsFalse(session.TryConsume(out ulong thirdSeq, out _));
        Assert.AreEqual(3UL, thirdSeq);
        clock.Valid = true;
        clock.Now = 6UL;
        Assert.IsFalse(session.TryConsume(out ulong regressedSeq, out _));
        Assert.AreEqual(4UL, regressedSeq);
        clock.Now = 20UL;
        Assert.IsTrue(session.TryConsume(out ulong fourthSeq, out ulong fourthTime));
        Assert.AreEqual(5UL, fourthSeq);
        Assert.AreEqual(20UL, fourthTime);
    }

    [Test]
    public void BuilderAndTypedFakeTransportPreserveAllElevenFields()
    {
        var wire = new RecordingWire();
        var sink = new RosTcpObjectInteractionEvidenceSink(wire);
        ObjectInteractionEvidenceData data = Data(timestamp: ulong.MaxValue);
        Assert.IsTrue(sink.TryEmit(Topic1, data, out string reason), reason);
        Assert.AreEqual(1, wire.Messages.Count);
        ParticipantBottleInteractionEvidenceMsg message = wire.Messages[0];
        Assert.AreEqual("user_1", message.participant_id);
        Assert.AreEqual("quest_writer", message.writer_id);
        Assert.AreEqual(data.WriterSession, message.writer_session);
        Assert.AreEqual(1UL, message.sequence);
        Assert.AreEqual(data.ClockDomain, message.clock_domain);
        Assert.AreEqual(ulong.MaxValue, message.source_timestamp_ns);
        Assert.AreEqual(Key.SourceId, message.source_id);
        Assert.AreEqual(Key.SessionId, message.session_id);
        Assert.AreEqual(Key.ObjectId, message.object_id);
        Assert.AreEqual(ParticipantBottleInteractionEvidenceMsg.TRUE, message.interaction_state);
        Assert.AreEqual(ParticipantBottleInteractionEvidenceMsg.SOURCE_MRTK_SELECTION,
            message.source_type);
        Assert.IsFalse(sink.TryEmit(Topic2, data, out _));
        Assert.AreEqual(1, wire.Messages.Count);
    }

    [Test]
    public void User2TypedTopicRejectsUser1Evidence()
    {
        var wire = new RecordingWire();
        var sink = new RosTcpObjectInteractionEvidenceSink(wire);
        Assert.IsTrue(sink.TryEmit(Topic2, Data(participant: "user_2"), out _));
        Assert.AreEqual("user_2", wire.Messages[0].participant_id);
        Assert.IsFalse(sink.TryEmit(Topic1, Data(participant: "user_2"), out _));
        Assert.AreEqual(1, wire.Messages.Count);
    }

    [Test]
    public void ShortEnterExitKeepsTwoOrderedTypedMessages()
    {
        var wire = new RecordingWire();
        var sink = new RosTcpObjectInteractionEvidenceSink(wire);
        Assert.IsTrue(sink.TryEmit(Topic1, Data(), out _));
        Assert.IsTrue(sink.TryEmit(Topic1,
            Data(state: ObjectInteractionTruth.False, sequence: 2UL, timestamp: 101UL),
            out _));
        Assert.AreEqual(2, wire.Messages.Count);
        Assert.AreEqual(ParticipantBottleInteractionEvidenceMsg.TRUE,
            wire.Messages[0].interaction_state);
        Assert.AreEqual(ParticipantBottleInteractionEvidenceMsg.FALSE,
            wire.Messages[1].interaction_state);
        Assert.AreEqual(1UL, wire.Messages[0].sequence);
        Assert.AreEqual(2UL, wire.Messages[1].sequence);
        Assert.AreNotSame(wire.Messages[0], wire.Messages[1]);
    }

    [Test]
    public void BuilderRejectsUnsupportedSourceStateAndMissingFullKey()
    {
        Assert.IsFalse(ObjectInteractionEvidenceMessageBuilder.TryBuild(
            Data(source: (ObjectInteractionSource)2), Topic1, out _, out _));
        Assert.IsFalse(ObjectInteractionEvidenceMessageBuilder.TryBuild(
            Data(state: (ObjectInteractionTruth)3), Topic1, out _, out _));
        ObjectInteractionEvidenceData missing = new ObjectInteractionEvidenceData(
            "user_1", "quest_writer", Guid.NewGuid().ToString("D"), 1UL,
            "invalid", 1UL, default, ObjectInteractionTruth.True,
            ObjectInteractionSource.MrtkSelection);
        Assert.IsFalse(ObjectInteractionEvidenceMessageBuilder.TryBuild(
            missing, Topic1, out _, out _));
    }

    [Test]
    public void GeneratedTypeHasExactSchemaConstantsAndSerializerRoundTrip()
    {
        string path = Path.Combine(Application.dataPath, "ROSMessageSource",
            "share_semantic_interfaces", "msg", "ParticipantBottleInteractionEvidence.msg");
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path))
            Assert.AreEqual("5190B4B4F63D14953287702A9473D128DFD363A944DB715183CE3F9554727603",
                BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty));
        string[] names = { "participant_id", "writer_id", "writer_session", "sequence",
            "clock_domain", "source_timestamp_ns", "source_id", "session_id",
            "object_id", "interaction_state", "source_type" };
        Type[] types = { typeof(string), typeof(string), typeof(string), typeof(ulong),
            typeof(string), typeof(ulong), typeof(string), typeof(string),
            typeof(ulong), typeof(byte), typeof(byte) };
        FieldInfo[] fields = typeof(ParticipantBottleInteractionEvidenceMsg)
            .GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(field => field.MetadataToken).ToArray();
        Assert.AreEqual(11, fields.Length);
        for (int i = 0; i < fields.Length; i++)
        {
            Assert.AreEqual(names[i], fields[i].Name);
            Assert.AreEqual(types[i], fields[i].FieldType);
        }
        Assert.AreEqual(0, ParticipantBottleInteractionEvidenceMsg.UNKNOWN);
        Assert.AreEqual(1, ParticipantBottleInteractionEvidenceMsg.FALSE);
        Assert.AreEqual(2, ParticipantBottleInteractionEvidenceMsg.TRUE);
        Assert.AreEqual(1, ParticipantBottleInteractionEvidenceMsg.SOURCE_MRTK_SELECTION);
        Assert.IsTrue(ObjectInteractionEvidenceMessageBuilder.TryBuild(
            Data(timestamp: ulong.MaxValue), Topic1,
            out ParticipantBottleInteractionEvidenceMsg original, out _));
        var serializer = new MessageSerializer();
        serializer.SerializeMessage(original);
        var deserializer = new MessageDeserializer();
        deserializer.InitWithBuffer(serializer.GetBytes());
        ParticipantBottleInteractionEvidenceMsg decoded =
            ParticipantBottleInteractionEvidenceMsg.Deserialize(deserializer);
        for (int i = 0; i < fields.Length; i++)
            Assert.AreEqual(fields[i].GetValue(original), fields[i].GetValue(decoded), names[i]);
    }

    [Test]
    public void PreviousGeneratedMessageIsNotMutatedByLaterBuild()
    {
        Assert.IsTrue(ObjectInteractionEvidenceMessageBuilder.TryBuild(
            Data(), Topic1, out ParticipantBottleInteractionEvidenceMsg first, out _));
        Assert.IsTrue(ObjectInteractionEvidenceMessageBuilder.TryBuild(
            Data(state: ObjectInteractionTruth.False, sequence: 2UL, timestamp: 200UL),
            Topic1, out ParticipantBottleInteractionEvidenceMsg second, out _));
        Assert.AreNotSame(first, second);
        Assert.AreEqual(ParticipantBottleInteractionEvidenceMsg.TRUE, first.interaction_state);
        Assert.AreEqual(1UL, first.sequence);
        Assert.AreEqual(ParticipantBottleInteractionEvidenceMsg.FALSE, second.interaction_state);
    }

    [Test]
    public void AvatarPrefabProducerIsPresentAndDisabled()
    {
        const string path = "Assets/Prefabs/PhotonSharedMR/NetworkUserAvatar.prefab";
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        try
        {
            ObjectInteractionEvidencePublisher producer =
                root.GetComponent<ObjectInteractionEvidencePublisher>();
            Assert.IsNotNull(producer);
            Assert.IsFalse(producer.enabled);
            MethodInfo canRemain = typeof(ObjectInteractionEvidencePublisher).GetMethod(
                "CanRemainWriter", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsFalse((bool)canRemain.Invoke(producer, null));
            var wire = new RecordingSink();
            producer.SetOfflineSink(wire);
            Assert.AreEqual(0, wire.Evidence.Count);
            Assert.AreEqual(0UL, producer.NextSequence);
            MethodInfo interval = typeof(ObjectInteractionEvidencePublisher).GetMethod(
                "ValidHeartbeatInterval", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo configured = typeof(ObjectInteractionEvidencePublisher).GetField(
                "activeHeartbeatIntervalSeconds", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(interval);
            Assert.IsNotNull(configured);
            foreach (float invalid in new[] { 0f, -1f, 0.01f,
                float.NaN, float.PositiveInfinity })
            {
                configured.SetValue(producer, invalid);
                Assert.IsFalse((bool)interval.Invoke(producer, null));
            }
            configured.SetValue(producer, 1f);
            Assert.IsTrue((bool)interval.Invoke(producer, null));
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(root);
        }
    }

    [Test]
    public void BottleCallbackRelayCarriesExactTargetAndInvalidatesOnDisable()
    {
        GameObject bottle = new GameObject("event source");
        Action<NetworkedSharedSceneObject, IXRSelectInteractor> entered = null;
        Action<NetworkedSharedSceneObject, IXRSelectInteractor> exited = null;
        Action<NetworkedSharedSceneObject> invalidated = null;
        try
        {
            ObjectManipulator manipulator = bottle.AddComponent<ObjectManipulator>();
            NetworkedSharedSceneObject target = bottle.AddComponent<NetworkedSharedSceneObject>();
            int enterCount = 0, exitCount = 0, invalidationCount = 0;
            entered = (source, _) => { Assert.AreSame(target, source); enterCount++; };
            exited = (source, _) => { Assert.AreSame(target, source); exitCount++; };
            invalidated = source => { Assert.AreSame(target, source); invalidationCount++; };
            NetworkedSharedSceneObject.ObjectManipulatorSelectEntered += entered;
            NetworkedSharedSceneObject.ObjectManipulatorSelectExited += exited;
            NetworkedSharedSceneObject.ObjectManipulatorSourceInvalidated += invalidated;
            MethodInfo onEnter = typeof(NetworkedSharedSceneObject).GetMethod(
                "OnInteractionEvidenceEntered", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo onExit = typeof(NetworkedSharedSceneObject).GetMethod(
                "OnInteractionEvidenceExited", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo register = typeof(NetworkedSharedSceneObject).GetMethod(
                "RegisterInteractionEvidenceCallbacks", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(onEnter);
            Assert.IsNotNull(onExit);
            Assert.IsNotNull(register);
            register.Invoke(target, null); // EditMode does not invoke the runtime registration lifecycle.
            onEnter.Invoke(target, new object[]
                { new SelectEnterEventArgs { interactableObject = manipulator } });
            onExit.Invoke(target, new object[]
                { new SelectExitEventArgs { interactableObject = manipulator } });
            Assert.AreEqual(1, enterCount);
            Assert.AreEqual(1, exitCount);
            MethodInfo onDisable = typeof(NetworkedSharedSceneObject).GetMethod(
                "OnDisable", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(onDisable);
            onDisable.Invoke(target, null); // EditMode does not invoke this runtime lifecycle.
            Assert.AreEqual(1, invalidationCount);
        }
        finally
        {
            if (entered != null)
                NetworkedSharedSceneObject.ObjectManipulatorSelectEntered -= entered;
            if (exited != null)
                NetworkedSharedSceneObject.ObjectManipulatorSelectExited -= exited;
            if (invalidated != null)
                NetworkedSharedSceneObject.ObjectManipulatorSourceInvalidated -= invalidated;
            UnityEngine.Object.DestroyImmediate(bottle);
        }
    }

    [Test]
    public void KnownRelationRetirementEmitsUnknownOnceAndStopsHeartbeat()
    {
        var host = new GameObject("offline publisher");
        var bottle = new GameObject("prior verified Bottle");
        try
        {
            ObjectInteractionEvidencePublisher producer =
                host.AddComponent<ObjectInteractionEvidencePublisher>();
            NetworkedSharedSceneObject target =
                bottle.AddComponent<NetworkedSharedSceneObject>();
            var sink = new RecordingSink();
            var session = new ObjectInteractionWriterSession(SharedMRParticipantId.User1,
                "quest_writer", new FakeClock { Now = 100UL });
            var dispatcher = new ObjectInteractionEvidenceDispatcher(
                SharedMRParticipantId.User1, session, sink);
            Type type = typeof(ObjectInteractionEvidencePublisher);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            type.GetField("session", flags).SetValue(producer, session);
            type.GetField("dispatcher", flags).SetValue(producer, dispatcher);
            type.GetField("logStateChanges", flags).SetValue(producer, false);
            Type relationType = type.GetNestedType("ActiveRelation", BindingFlags.NonPublic);
            object relation = Activator.CreateInstance(relationType, true);
            relationType.GetField("Target").SetValue(relation, target);
            relationType.GetField("Identity").SetValue(relation, Key);
            ObjectInteractionSelectionState selection =
                (ObjectInteractionSelectionState)relationType.GetField("Selection").GetValue(relation);
            Assert.IsTrue(selection.Enter(new object()));
            IDictionary active = (IDictionary)type.GetField("activeRelations", flags)
                .GetValue(producer);
            active.Add(UnityObjectIdentity.LocalId(target), relation);
            type.GetMethod("RetireTarget", flags).Invoke(producer,
                new object[] { target, "SourceInvalidated" });
            Assert.AreEqual(1, sink.Evidence.Count);
            Assert.AreEqual(ObjectInteractionTruth.Unknown, sink.Evidence[0].State);
            Assert.AreEqual(Key, sink.Evidence[0].Identity);
            Assert.AreEqual(1UL, sink.Evidence[0].Sequence);
            Assert.AreEqual(0, producer.ActiveRelationCount);
            type.GetMethod("HeartbeatActiveRelations", flags).Invoke(producer, null);
            Assert.AreEqual(1, sink.Evidence.Count);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(host);
            UnityEngine.Object.DestroyImmediate(bottle);
        }
    }

    [Test]
    public void PublisherHasNoLegacyRayGrabOrSceneSweepDependency()
    {
        string source = File.ReadAllText(Path.Combine(Application.dataPath,
            "Scripts", "ROS", "ObjectInteractionEvidencePublisher.cs"));
        string boundary = File.ReadAllText(Path.Combine(Application.dataPath,
            "Scripts", "ROS", "ObjectInteractionEvidenceRosBoundary.cs"));
        foreach (string forbidden in new[] { "ObjectHit", "BottleAreaChecker",
            "IsLocalGrabActive", "FindObjectsOfType", "FindGameObjectsWithTag",
            "Physics.Raycast", "JsonUtility", "DateTime.Now" })
        {
            Assert.IsFalse(source.Contains(forbidden), forbidden);
            Assert.IsFalse(boundary.Contains(forbidden), forbidden);
        }
        Assert.AreEqual(1, Enum.GetValues(typeof(ObjectInteractionSource)).Length);
    }
}
#endif
