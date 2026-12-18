#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using NUnit.Framework;
using RosMessageTypes.ShareSemanticInterfaces;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEngine;

public sealed class ParticipantHumanSnapshotRosBoundaryTests
{
    private sealed class FakeTransport : IHumanSnapshotTransport
    {
        public readonly List<string> Topics = new List<string>();
        public readonly List<ParticipantHumanSnapshotMsg> Messages =
            new List<ParticipantHumanSnapshotMsg>();

        public bool TryPublish(string topic, ParticipantHumanSnapshotMsg message, out string reason)
        {
            Topics.Add(topic);
            Messages.Add(message);
            reason = "FakeQueued";
            return true;
        }
    }

    private sealed class FakeSource : IHumanSnapshotSource
    {
        public bool HeadValid = true, MiddleValid = true, ThumbValid = true, IndexValid = true;
        public bool TryGetHead(out Vector3 position, out Vector3 forward)
        {
            position = Vector3.one;
            forward = Vector3.forward;
            return HeadValid;
        }
        public bool TryGetMiddleProximal(out Vector3 position)
        {
            position = new Vector3(4f, 2f, 3f);
            return MiddleValid;
        }
        public bool TryGetThumbTip(out Vector3 position)
        {
            position = new Vector3(5f, 2f, 3f);
            return ThumbValid;
        }
        public bool TryGetIndexTip(out Vector3 position)
        {
            position = new Vector3(6f, 2f, 3f);
            return IndexValid;
        }
    }

    private sealed class FakeClock : IHumanSnapshotClock
    {
        public ulong Now;
        public bool TryGetTimestampNs(out ulong timestampNs)
        {
            timestampNs = Now;
            return true;
        }
    }

    private static HumanSnapshotData Fixture(string participant = "user_1",
        ulong sequence = 123UL, ulong timestamp = 987654321012345678UL,
        string writer = "human_snapshot_producer", string writerSession =
            "550e8400-e29b-41d4-a716-446655440000", string clock = "quest_stopwatch",
        string frame = "unity_world_local", string frameSession = "frame-session-001",
        Vector3? head = null, Vector3? forward = null, Vector3? middle = null,
        Vector3? thumb = null, Vector3? index = null)
    {
        return new HumanSnapshotData(participant, writer, writerSession, sequence,
            clock, timestamp, frame, frameSession,
            head ?? new Vector3(1.1f, 2.2f, 3.3f),
            forward ?? new Vector3(0.6f, 0.8f, 0f),
            middle ?? new Vector3(4.1f, 4.2f, 4.3f),
            thumb ?? new Vector3(5.1f, 5.2f, 5.3f),
            index ?? new Vector3(6.1f, 6.2f, 6.3f));
    }

    private static string Topic(string participant) =>
        "/share/users/" + participant + "/human_snapshot";

    [Test]
    public void ExactFixtureMapsAllThirteenFieldsWithoutCoordinateConversion()
    {
        HumanSnapshotData input = Fixture();
        Assert.IsTrue(ParticipantHumanSnapshotMessageBuilder.TryBuild(
            input, Topic("user_1"), out ParticipantHumanSnapshotMsg msg, out string reason), reason);
        Assert.AreEqual("user_1", msg.participant_id);
        Assert.AreEqual("human_snapshot_producer", msg.writer_id);
        Assert.AreEqual("550e8400-e29b-41d4-a716-446655440000", msg.writer_session);
        Assert.AreEqual(123UL, msg.sequence);
        Assert.AreEqual("quest_stopwatch", msg.clock_domain);
        Assert.AreEqual(987654321012345678UL, msg.source_timestamp_ns);
        Assert.AreEqual("unity_world_local", msg.frame_id);
        Assert.AreEqual("frame-session-001", msg.frame_session);
        Assert.AreEqual((double)input.HeadPosition.x, msg.head_position.x);
        Assert.AreEqual((double)input.HeadPosition.y, msg.head_position.y);
        Assert.AreEqual((double)input.HeadPosition.z, msg.head_position.z);
        Assert.AreEqual((double)input.HeadForward.x, msg.head_forward.x);
        Assert.AreEqual((double)input.HeadForward.y, msg.head_forward.y);
        Assert.AreEqual((double)input.HeadForward.z, msg.head_forward.z);
        Assert.AreEqual((double)input.MiddleProximalPosition.x, msg.middle_proximal_position.x);
        Assert.AreEqual((double)input.MiddleProximalPosition.y, msg.middle_proximal_position.y);
        Assert.AreEqual((double)input.MiddleProximalPosition.z, msg.middle_proximal_position.z);
        Assert.AreEqual((double)input.ThumbTipPosition.x, msg.thumb_tip_position.x);
        Assert.AreEqual((double)input.ThumbTipPosition.y, msg.thumb_tip_position.y);
        Assert.AreEqual((double)input.ThumbTipPosition.z, msg.thumb_tip_position.z);
        Assert.AreEqual((double)input.IndexTipPosition.x, msg.index_tip_position.x);
        Assert.AreEqual((double)input.IndexTipPosition.y, msg.index_tip_position.y);
        Assert.AreEqual((double)input.IndexTipPosition.z, msg.index_tip_position.z);
    }

    [TestCase(0UL, 0UL)]
    [TestCase(1UL, 1UL)]
    [TestCase(ulong.MaxValue, ulong.MaxValue)]
    public void UnsignedBoundariesAreBitExact(ulong sequence, ulong timestamp)
    {
        Assert.IsTrue(ParticipantHumanSnapshotMessageBuilder.TryBuild(
            Fixture(sequence: sequence, timestamp: timestamp), Topic("user_1"),
            out ParticipantHumanSnapshotMsg msg, out _));
        Assert.AreEqual(sequence, msg.sequence);
        Assert.AreEqual(timestamp, msg.source_timestamp_ns);
    }

    [TestCase("user_1")]
    [TestCase("user_2")]
    public void FakeTypedTransportRoutesOneIndependentMessage(string participant)
    {
        var wire = new FakeTransport();
        var sink = new RosTcpHumanSnapshotSink(wire);
        Assert.IsTrue(sink.TryEmit(Topic(participant), Fixture(participant), out string reason), reason);
        Assert.AreEqual(1, wire.Messages.Count);
        Assert.AreEqual(Topic(participant), wire.Topics[0]);
        Assert.AreEqual(participant, wire.Messages[0].participant_id);
    }

    [Test]
    public void RejectsUnsupportedAndMismatchedParticipantBeforeMessageCreation()
    {
        var wire = new FakeTransport();
        var sink = new RosTcpHumanSnapshotSink(wire);
        Assert.IsFalse(sink.TryEmit(Topic("user_2"), Fixture(), out _));
        Assert.IsFalse(sink.TryEmit(Topic("user_3"), Fixture("user_3"), out _));
        Assert.IsFalse(sink.TryEmit(Topic("user_1"), Fixture(""), out _));
        Assert.AreEqual(0, wire.Messages.Count);
    }

    [Test]
    public void UninitializedSnapshotDoesNotCreateOrPublishMessage()
    {
        var wire = new FakeTransport();
        Assert.IsFalse(new RosTcpHumanSnapshotSink(wire).TryEmit(
            Topic("user_1"), default, out _));
        Assert.AreEqual(0, wire.Messages.Count);
    }

    [Test]
    public void ProductionTransportRejectsMismatchedParticipantBeforeRosConnection()
    {
        Assert.IsTrue(ParticipantHumanSnapshotMessageBuilder.TryBuild(
            Fixture(), Topic("user_1"), out ParticipantHumanSnapshotMsg msg, out _));
        Assert.IsFalse(new RosTcpHumanSnapshotTransport().TryPublish(
            Topic("user_2"), msg, out string reason));
        Assert.AreEqual("ParticipantTopicMismatch", reason);
    }

    [Test]
    public void EmptyIdentityClockAndFrameFieldsAreRejected()
    {
        var values = new[]
        {
            Fixture(writer: ""), Fixture(writerSession: ""), Fixture(clock: ""),
            Fixture(frame: ""), Fixture(frameSession: "")
        };
        var wire = new FakeTransport();
        var sink = new RosTcpHumanSnapshotSink(wire);
        foreach (HumanSnapshotData value in values)
            Assert.IsFalse(sink.TryEmit(Topic("user_1"), value, out _));
        Assert.AreEqual(0, wire.Messages.Count);
    }

    [Test]
    public void NonfinitePositionsAndZeroOrNonfiniteForwardAreRejected()
    {
        var values = new[]
        {
            Fixture(head: new Vector3(float.NaN, 0f, 0f)),
            Fixture(middle: new Vector3(float.PositiveInfinity, 0f, 0f)),
            Fixture(thumb: new Vector3(0f, float.NegativeInfinity, 0f)),
            Fixture(index: new Vector3(0f, 0f, float.NaN)),
            Fixture(forward: Vector3.zero),
            Fixture(forward: new Vector3(float.NaN, 0f, 0f))
        };
        var wire = new FakeTransport();
        var sink = new RosTcpHumanSnapshotSink(wire);
        foreach (HumanSnapshotData value in values)
            Assert.IsFalse(sink.TryEmit(Topic("user_1"), value, out _));
        Assert.AreEqual(0, wire.Messages.Count);
    }

    [TestCase("head")]
    [TestCase("middle")]
    [TestCase("thumb")]
    [TestCase("index")]
    public void MissingTrackingSuppressesBuilderAndTransport(string missing)
    {
        var source = new FakeSource();
        source.HeadValid = missing != "head";
        source.MiddleValid = missing != "middle";
        source.ThumbValid = missing != "thumb";
        source.IndexValid = missing != "index";
        var wire = new FakeTransport();
        var sampler = new HumanSnapshotSampler(SharedMRParticipantId.User1,
            "quest_test_1", source, new FakeClock { Now = 1UL });
        var dispatcher = new HumanSnapshotDispatcher(SharedMRParticipantId.User1,
            sampler, new RosTcpHumanSnapshotSink(wire));
        Assert.IsFalse(dispatcher.TryProduce(SharedMRParticipantId.User1, out _));
        Assert.AreEqual(0, wire.Messages.Count);
        Assert.AreEqual(1UL, dispatcher.InvalidCount);
    }

    [Test]
    public void InvalidAttemptLeavesSequenceGapAndPriorMessageUnchanged()
    {
        var source = new FakeSource();
        var clock = new FakeClock { Now = 100UL };
        var wire = new FakeTransport();
        var sampler = new HumanSnapshotSampler(SharedMRParticipantId.User1,
            "quest_test_1", source, clock);
        var dispatcher = new HumanSnapshotDispatcher(SharedMRParticipantId.User1,
            sampler, new RosTcpHumanSnapshotSink(wire));
        Assert.IsTrue(dispatcher.TryProduce(SharedMRParticipantId.User1, out _));
        ParticipantHumanSnapshotMsg first = wire.Messages[0];
        source.MiddleValid = false;
        clock.Now = 101UL;
        Assert.IsFalse(dispatcher.TryProduce(SharedMRParticipantId.User1, out _));
        source.MiddleValid = true;
        clock.Now = 102UL;
        Assert.IsTrue(dispatcher.TryProduce(SharedMRParticipantId.User1, out _));
        Assert.AreEqual(2, wire.Messages.Count);
        Assert.AreEqual(1UL, first.sequence);
        Assert.AreEqual(3UL, wire.Messages[1].sequence);
        Assert.AreEqual(100UL, first.source_timestamp_ns);
        Assert.AreEqual(102UL, wire.Messages[1].source_timestamp_ns);
        Assert.AreNotSame(first, wire.Messages[1]);
    }

    [Test]
    public void AttemptOneHundredThenInvalidOneHundredOneThenValidOneHundredTwo()
    {
        var source = new FakeSource();
        var clock = new FakeClock();
        var sampler = new HumanSnapshotSampler(SharedMRParticipantId.User1,
            "quest_test_1", source, clock);
        for (ulong i = 1UL; i < 100UL; i++)
        {
            clock.Now = i;
            Assert.IsTrue(sampler.TrySample(SharedMRParticipantId.User1, out _, out _));
        }
        var wire = new FakeTransport();
        var dispatcher = new HumanSnapshotDispatcher(SharedMRParticipantId.User1,
            sampler, new RosTcpHumanSnapshotSink(wire));
        clock.Now = 100UL;
        Assert.IsTrue(dispatcher.TryProduce(SharedMRParticipantId.User1, out _));
        source.IndexValid = false;
        clock.Now = 101UL;
        Assert.IsFalse(dispatcher.TryProduce(SharedMRParticipantId.User1, out _));
        source.IndexValid = true;
        clock.Now = 102UL;
        Assert.IsTrue(dispatcher.TryProduce(SharedMRParticipantId.User1, out _));
        Assert.AreEqual(2, wire.Messages.Count);
        Assert.AreEqual(100UL, wire.Messages[0].sequence);
        Assert.AreEqual(102UL, wire.Messages[1].sequence);
    }

    [Test]
    public void OfficialGeneratedSerializerRoundTripsMetadataAndJointData()
    {
        Assert.IsTrue(ParticipantHumanSnapshotMessageBuilder.TryBuild(
            Fixture(sequence: ulong.MaxValue, timestamp: ulong.MaxValue),
            Topic("user_1"), out ParticipantHumanSnapshotMsg msg, out _));
        ParticipantHumanSnapshotMsg.Register();
        var serializer = new MessageSerializer();
        serializer.SerializeMessage(msg);
        var deserializer = new MessageDeserializer();
        ParticipantHumanSnapshotMsg parsed =
            deserializer.DeserializeMessage<ParticipantHumanSnapshotMsg>(serializer.GetBytes());
        Assert.AreEqual(msg.sequence, parsed.sequence);
        Assert.AreEqual(msg.source_timestamp_ns, parsed.source_timestamp_ns);
        Assert.AreEqual(msg.frame_session, parsed.frame_session);
        Assert.AreEqual(msg.head_position.x, parsed.head_position.x);
        Assert.AreEqual(msg.index_tip_position.z, parsed.index_tip_position.z);
    }

    [Test]
    public void OkamotoHandPointCanBeReconstructedFromMessageAlone()
    {
        Assert.IsTrue(ParticipantHumanSnapshotMessageBuilder.TryBuild(
            Fixture(), Topic("user_1"), out ParticipantHumanSnapshotMsg msg, out _));
        double x = .5 * msg.middle_proximal_position.x
            + .25 * msg.thumb_tip_position.x + .25 * msg.index_tip_position.x;
        double y = .5 * msg.middle_proximal_position.y
            + .25 * msg.thumb_tip_position.y + .25 * msg.index_tip_position.y;
        double z = .5 * msg.middle_proximal_position.z
            + .25 * msg.thumb_tip_position.z + .25 * msg.index_tip_position.z;
        Assert.AreEqual(4.85, x, 1e-5);
        Assert.AreEqual(4.95, y, 1e-5);
        Assert.AreEqual(5.05, z, 1e-5);
    }
}
#endif
