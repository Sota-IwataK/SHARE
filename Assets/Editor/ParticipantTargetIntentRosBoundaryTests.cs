#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using NUnit.Framework;
using RosMessageTypes.ShareSemanticInterfaces;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEngine;

public sealed class ParticipantTargetIntentRosBoundaryTests
{
    private sealed class RecordingWireTransport : IParticipantTargetIntentWireTransport
    {
        public bool Accept = true;
        public int Calls;
        public string Topic;
        public ParticipantTargetIntentMsg Last;

        public bool TryPublish(string topic, ParticipantTargetIntentMsg message, out string reason)
        {
            Calls++;
            Topic = topic;
            Last = message;
            reason = Accept ? "AcceptedForOfflineTest" : "RejectedForOfflineTest";
            return Accept;
        }
    }

    private static readonly string[] FieldNames =
    {
        "participant_id", "input_writer", "input_session", "input_sequence",
        "input_clock_domain", "input_timestamp_ns", "selected", "source_id",
        "session_id", "object_id"
    };
    private static readonly Type[] FieldTypes =
    {
        typeof(string), typeof(string), typeof(string), typeof(ulong),
        typeof(string), typeof(ulong), typeof(bool), typeof(string),
        typeof(string), typeof(ulong)
    };

    [Test]
    public void OfficialSchemaHashAndGeneratedFieldOrderTypesMatch()
    {
        string source = Path.Combine(Application.dataPath, "ROSMessageSource",
            "share_semantic_interfaces", "msg", "ParticipantTargetIntent.msg");
        Assert.IsTrue(File.Exists(source), source);
        byte[] sourceBytes = File.ReadAllBytes(source);
        Assert.AreEqual(357, sourceBytes.Length);
        using (var sha = SHA256.Create())
        {
            string hash = BitConverter.ToString(sha.ComputeHash(sourceBytes))
                .Replace("-", string.Empty);
            Assert.AreEqual(
                "2283470630A29A4CCC2FDBBBE7CDF553ADEC87520A5B7D8E8F3FBE9F90E1BC11",
                hash);
        }

        FieldInfo[] fields = typeof(ParticipantTargetIntentMsg)
            .GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(field => field.MetadataToken).ToArray();
        Assert.AreEqual(10, fields.Length);
        CollectionAssert.AreEqual(FieldNames, fields.Select(field => field.Name).ToArray());
        CollectionAssert.AreEqual(FieldTypes, fields.Select(field => field.FieldType).ToArray());
        Assert.AreEqual("share_semantic_interfaces/ParticipantTargetIntent",
            ParticipantTargetIntentMsg.k_RosMessageName);
    }

    [TestCase(0UL)]
    [TestCase(1UL)]
    [TestCase(ulong.MaxValue)]
    public void Uint64FieldsRoundTripWithoutSignedOrFloatConversion(ulong value)
    {
        var original = new ParticipantTargetIntentMsg(
            "user_1", "test_writer", "test_session", value,
            "unity_stopwatch/test_session", value,
            true, "A", "S1", value);
        ParticipantTargetIntentMsg decoded = RoundTrip(original);
        Assert.AreEqual(value, decoded.input_sequence);
        Assert.AreEqual(value, decoded.input_timestamp_ns);
        Assert.AreEqual(value, decoded.object_id);
    }

    [Test]
    public void SelectedObjectZeroAndExplicitClearRoundTripAllFields()
    {
        var selected = new ParticipantTargetIntentMsg(
            "user_1", "test_writer", "test_session", 0UL,
            "unity_stopwatch/test_session", 123UL,
            true, "A", "S1", 0UL);
        AssertEquivalent(selected, RoundTrip(selected));
        Assert.IsTrue(RoundTrip(selected).selected);
        Assert.AreEqual(0UL, RoundTrip(selected).object_id);

        var clear = new ParticipantTargetIntentMsg(
            "user_1", "test_writer", "test_session", 1UL,
            "unity_stopwatch/test_session", 124UL,
            false, string.Empty, string.Empty, 0UL);
        AssertEquivalent(clear, RoundTrip(clear));
    }

    [Test]
    public void PureBuilderMapsToTypedMessageAndTopicMatchesParticipant()
    {
        var key = new CanonicalBottleIdentity("tracker-a", "session-a", ulong.MaxValue);
        Assert.IsTrue(ParticipantTargetIntentBuilder.TryBuild(
            SharedMRParticipantId.User2, "writer", Guid.NewGuid().ToString("D"),
            9UL, "unity_stopwatch/test", 100UL,
            true, key, out ParticipantTargetIntentData data, out string reason), reason);
        Assert.IsTrue(ParticipantTargetIntentBuilder.TryResolveTopic(
            SharedMRParticipantId.User2, out string topic, out _));
        Assert.IsTrue(ParticipantTargetIntentBuilder.MatchesParticipantTopic(
            data.ParticipantId, topic));
        Assert.IsFalse(ParticipantTargetIntentBuilder.MatchesParticipantTopic(
            data.ParticipantId, "/share/toi/user_1/participant_target_intent"));

        ParticipantTargetIntentMsg wire = ParticipantTargetIntentRosMapper.ToMessage(data);
        Assert.AreEqual("user_2", wire.participant_id);
        Assert.AreEqual(key.SourceId, wire.source_id);
        Assert.AreEqual(key.SessionId, wire.session_id);
        Assert.AreEqual(key.ObjectId, wire.object_id);
        Assert.AreEqual(9UL, wire.input_sequence);
        AssertEquivalent(wire, RoundTrip(wire));
    }

    [Test]
    public void TypedSinkDoesNotOpenRosConnectionInEditMode()
    {
        var sink = new RosTcpParticipantTargetIntentSink();
        var data = new ParticipantTargetIntentData(
            "user_1", "writer", Guid.NewGuid().ToString("D"), 0UL,
            "unity_stopwatch/test", 1UL, false,
            string.Empty, string.Empty, 0UL);
        Assert.IsFalse(sink.TryEmit(
            "/share/toi/user_1/participant_target_intent", data, out string reason));
        Assert.AreEqual("RosTransportRequiresPlayMode", reason);
    }

    [Test]
    public void TypedSinkPassesGeneratedMessageToOfflineWireTransport()
    {
        var transport = new RecordingWireTransport();
        var sink = new RosTcpParticipantTargetIntentSink(transport);
        var session = new ParticipantTargetIntentSession();
        Assert.IsTrue(ParticipantTargetIntentBuilder.TryBuild(
            SharedMRParticipantId.User1, "writer", session.InputSession,
            0UL, session.ClockDomain, 55UL, true,
            new CanonicalBottleIdentity("A", "S1", 0UL),
            out ParticipantTargetIntentData selected, out string reason), reason);
        const string topic = "/share/toi/user_1/participant_target_intent";
        Assert.IsFalse(sink.TryEmit(
            "/share/toi/user_2/participant_target_intent", selected, out reason));
        Assert.AreEqual("IntentWireInvalid", reason);
        Assert.AreEqual(0, transport.Calls);

        Assert.IsTrue(sink.TryEmit(topic, selected, out reason), reason);
        Assert.AreEqual(1, transport.Calls);
        Assert.AreEqual(topic, transport.Topic);
        Assert.IsInstanceOf<ParticipantTargetIntentMsg>(transport.Last);
        Assert.IsTrue(transport.Last.selected);
        Assert.AreEqual("A", transport.Last.source_id);
        Assert.AreEqual("S1", transport.Last.session_id);
        Assert.AreEqual(0UL, transport.Last.object_id);
        Assert.AreEqual(0UL, transport.Last.input_sequence);
    }

    [Test]
    public void TypedClearAdvancesSequenceOnlyAfterWireTransportAccepts()
    {
        var transport = new RecordingWireTransport { Accept = false };
        var sink = new RosTcpParticipantTargetIntentSink(transport);
        var session = new ParticipantTargetIntentSession();
        var dispatcher = new ParticipantTargetIntentDispatcher(
            SharedMRParticipantId.User1, "writer", session, sink);
        Assert.IsFalse(dispatcher.TryClear(out _, out _));
        Assert.AreEqual(0UL, session.NextSequence);
        Assert.AreEqual(0UL, transport.Last.input_sequence);

        transport.Accept = true;
        Assert.IsTrue(dispatcher.TryClear(out ParticipantTargetIntentData first,
            out string reason), reason);
        Assert.AreEqual(0UL, first.InputSequence);
        Assert.AreEqual(1UL, session.NextSequence);
        Assert.IsFalse(transport.Last.selected);
        Assert.AreEqual(string.Empty, transport.Last.source_id);
        Assert.AreEqual(string.Empty, transport.Last.session_id);
        Assert.AreEqual(0UL, transport.Last.object_id);

        Assert.IsTrue(dispatcher.TryClear(out ParticipantTargetIntentData second,
            out reason), reason);
        Assert.AreEqual(1UL, second.InputSequence);
        Assert.AreEqual(1UL, transport.Last.input_sequence);
        Assert.AreEqual(2UL, session.NextSequence);
    }

    private static ParticipantTargetIntentMsg RoundTrip(ParticipantTargetIntentMsg original)
    {
        var serializer = new MessageSerializer();
        serializer.SerializeMessage(original);
        var deserializer = new MessageDeserializer();
        deserializer.InitWithBuffer(serializer.GetBytes());
        return ParticipantTargetIntentMsg.Deserialize(deserializer);
    }

    private static void AssertEquivalent(
        ParticipantTargetIntentMsg expected, ParticipantTargetIntentMsg actual)
    {
        foreach (string fieldName in FieldNames)
        {
            FieldInfo field = typeof(ParticipantTargetIntentMsg).GetField(fieldName);
            Assert.AreEqual(field.GetValue(expected), field.GetValue(actual), fieldName);
        }
    }
}
#endif
