#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using RosMessageTypes.ShareSemanticInterfaces;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEngine;

public sealed class CanonicalHoldIdentityWireTests
{
    private static readonly CanonicalBottleIdentity Key =
        new CanonicalBottleIdentity("tracker-a", "canonical-session-a", ulong.MaxValue);

    private static LocalHoldStateMsg Message(bool holds = true, bool canonical = true)
    {
        return new LocalHoldStateMsg
        {
            participant_id = "User1", session_id = "writer-a", sequence = 7UL,
            source_timestamp_valid = true, source_timestamp_ns = 100UL,
            valid = true, holds_object = holds,
            held_object_valid = holds, held_object_id = holds ? 42L : 0L,
            canonical_held_valid = canonical,
            canonical_held_source_id = canonical ? Key.SourceId : string.Empty,
            canonical_held_session_id = canonical ? Key.SessionId : string.Empty,
            canonical_held_object_id = canonical ? Key.ObjectId : 0UL
        };
    }

    [Test]
    public void I01_GeneratedRosMessageRoundTripPreservesFullHeldKey()
    {
        LocalHoldStateMsg input = Message(false);
        var serializer = new MessageSerializer();
        serializer.SerializeMessage(input);
        var deserializer = new MessageDeserializer();
        deserializer.InitWithBuffer(serializer.GetBytes());
        LocalHoldStateMsg output = LocalHoldStateMsg.Deserialize(deserializer);
        Assert.IsFalse(output.holds_object);
        Assert.IsTrue(output.canonical_held_valid);
        Assert.AreEqual(Key.SourceId, output.canonical_held_source_id);
        Assert.AreEqual(Key.SessionId, output.canonical_held_session_id);
        Assert.AreEqual(Key.ObjectId, output.canonical_held_object_id);
    }

    [Test]
    public void I02_RosAuthoritySchemaMatchesGeneratedFieldNamesTypesAndOrder()
    {
        string source = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..",
            "shear_ws_ros_lf", "src", "share_semantic_interfaces", "msg",
            "LocalHoldState.msg"));
        Assert.IsTrue(File.Exists(source), "ROS .msg authority must be available: " + source);
        var declarations = File.ReadAllLines(source)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
            .Select(line => line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
        FieldInfo[] fields = typeof(LocalHoldStateMsg)
            .GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(field => field.MetadataToken).ToArray();
        Assert.AreEqual(declarations.Length, fields.Length);
        for (int i = 0; i < fields.Length; i++)
        {
            Assert.AreEqual(declarations[i][1], fields[i].Name, "field " + i);
            string rosType = declarations[i][0];
            Type expected = rosType == "string" ? typeof(string)
                : rosType == "bool" ? typeof(bool)
                : rosType == "uint64" ? typeof(ulong)
                : rosType == "int64" ? typeof(long)
                : rosType == "float64" ? typeof(double)
                : rosType == "string[]" ? typeof(string[])
                : rosType == "bool[]" ? typeof(bool[])
                : rosType == "int64[]" ? typeof(long[])
                : null;
            Assert.IsNotNull(expected, rosType);
            Assert.AreEqual(expected, fields[i].FieldType, fields[i].Name);
        }
    }

    [Test]
    public void I03_MapperPreservesFullKeyAndWriterSequence()
    {
        Assert.IsTrue(LocalHoldRosMapper.TryMap(Message(), out LocalHoldRosSnapshot mapped));
        Assert.AreEqual(Key, mapped.semantic.canonical_held_key.Value);
        Assert.AreEqual("writer-a", mapped.semantic.session_id);
        Assert.AreEqual(7UL, mapped.semantic.sequence);
    }

    [Test]
    public void I05_ReducerPreservesKeyWithTheAcceptedSample()
    {
        Assert.IsTrue(LocalHoldRosMapper.TryMap(Message(), out LocalHoldRosSnapshot mapped));
        var reducer = new PairSemanticStateReducer(SharedMRParticipantId.User1);
        Assert.IsTrue(reducer.TryApply(mapped.semantic, 500, 12, out PairSemanticState pair));
        Assert.AreEqual(Key, pair.canonical_held_key.Value);
        Assert.AreEqual("writer-a", pair.session_id);
        Assert.AreEqual(7UL, pair.source_sequence);
        Assert.AreEqual(500L, pair.receive_time);
        Assert.AreEqual(12, pair.receive_tick);
    }

    [Test]
    public void I08_I09_HeldKeySurvivesNormalReleaseSample()
    {
        var reducer = new PairSemanticStateReducer(SharedMRParticipantId.User1);
        Assert.IsTrue(LocalHoldRosMapper.TryMap(Message(), out LocalHoldRosSnapshot holding));
        Assert.IsTrue(reducer.TryApply(holding.semantic, 500, 12, out PairSemanticState first));
        Assert.IsTrue(first.holds_object);
        Assert.AreEqual(Key, first.canonical_held_key.Value);
        LocalHoldStateMsg released = Message(false);
        released.sequence = 8UL;
        Assert.IsTrue(LocalHoldRosMapper.TryMap(released, out LocalHoldRosSnapshot release));
        Assert.IsTrue(reducer.TryApply(release.semantic, 520, 13, out PairSemanticState second));
        Assert.IsFalse(second.holds_object);
        Assert.IsFalse(second.held_object_valid);
        Assert.AreEqual(Key, second.canonical_held_key.Value);
        Assert.AreEqual(8UL, second.source_sequence);
        Assert.AreEqual(520L, second.receive_time);
    }

    [Test]
    public void I12_I13_NewWriterOrStaleSampleCannotReuseOldKey()
    {
        var reducer = new PairSemanticStateReducer(SharedMRParticipantId.User1);
        Assert.IsTrue(LocalHoldRosMapper.TryMap(Message(), out LocalHoldRosSnapshot holding));
        Assert.IsTrue(reducer.TryApply(holding.semantic, 500, 12, out PairSemanticState first));
        PairSemanticState stale = PairSemanticStateReducer.ApplyFreshness(first, 2000, 1000);
        Assert.IsTrue(stale.stale);
        Assert.IsFalse(stale.valid);
        Assert.IsFalse(stale.canonical_held_key.HasValue);
        LocalHoldStateMsg nextWriter = Message(false, false);
        nextWriter.session_id = "writer-b";
        nextWriter.sequence = 1UL;
        reducer.SetStaleAfter(1000);
        Assert.IsTrue(LocalHoldRosMapper.TryMap(nextWriter, out LocalHoldRosSnapshot next));
        Assert.IsTrue(reducer.TryApply(next.semantic, 2000, 30, out PairSemanticState second));
        Assert.IsFalse(second.canonical_held_key.HasValue);
    }

    [Test]
    public void I14_NumericHeldIdCannotCreateCanonicalKey()
    {
        LocalHoldStateMsg input = Message(true, false);
        input.held_object_id = 42L;
        Assert.IsTrue(LocalHoldRosMapper.TryMap(input, out LocalHoldRosSnapshot mapped));
        Assert.IsFalse(mapped.semantic.canonical_held_key.HasValue);
    }

    [Test]
    public void I15_EachCanonicalKeyPartChangesIdentity()
    {
        Assert.AreNotEqual(Key, new CanonicalBottleIdentity("tracker-b", Key.SessionId, Key.ObjectId));
        Assert.AreNotEqual(Key, new CanonicalBottleIdentity(Key.SourceId, "other", Key.ObjectId));
        Assert.AreNotEqual(Key, new CanonicalBottleIdentity(Key.SourceId, Key.SessionId, 42UL));
    }
}
#endif
