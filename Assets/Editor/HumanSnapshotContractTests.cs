#if UNITY_EDITOR
using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public sealed class HumanSnapshotContractTests
{
    private sealed class FakeSource : IHumanSnapshotSource
    {
        public bool HeadValid = true, MiddleValid = true, ThumbValid = true, IndexValid = true;
        public Vector3 Head = new Vector3(1f, 2f, 3f);
        public Vector3 Forward = new Vector3(0f, 0f, 2f);
        public Vector3 Middle = new Vector3(2f, 4f, 6f);
        public Vector3 Thumb = new Vector3(4f, 6f, 8f);
        public Vector3 Index = new Vector3(6f, 8f, 10f);
        public int HeadCalls, MiddleCalls, ThumbCalls, IndexCalls;

        public bool TryGetHead(out Vector3 position, out Vector3 forward)
        {
            HeadCalls++;
            position = Head;
            forward = Forward;
            return HeadValid;
        }
        public bool TryGetMiddleProximal(out Vector3 position)
        {
            MiddleCalls++;
            position = Middle;
            return MiddleValid;
        }
        public bool TryGetThumbTip(out Vector3 position)
        {
            ThumbCalls++;
            position = Thumb;
            return ThumbValid;
        }
        public bool TryGetIndexTip(out Vector3 position)
        {
            IndexCalls++;
            position = Index;
            return IndexValid;
        }
    }

    private sealed class FakeClock : IHumanSnapshotClock
    {
        public ulong Now;
        public bool Valid = true;
        public bool TryGetTimestampNs(out ulong timestampNs)
        {
            timestampNs = Now;
            return Valid;
        }
    }

    private sealed class FakeSink : IHumanSnapshotSink
    {
        public bool Accept = true;
        public int Calls;
        public string Topic;
        public HumanSnapshotData Last;
        public bool TryEmit(string topic, HumanSnapshotData snapshot, out string reason)
        {
            Calls++;
            Topic = topic;
            Last = snapshot;
            reason = Accept ? "FakeAccepted" : "FakeRejected";
            return Accept;
        }
    }

    private static HumanSnapshotSampler NewSampler(FakeSource source, FakeClock clock,
        SharedMRParticipantId participant = SharedMRParticipantId.User1)
    {
        return new HumanSnapshotSampler(participant, "quest_test_1", source, clock);
    }

    [Test]
    public void A01_A07_A08_F01_F02_F04_F05_ValidRawSnapshotIsOneSamplingOperation()
    {
        var source = new FakeSource();
        var clock = new FakeClock { Now = 123UL };
        var sampler = NewSampler(source, clock);
        Assert.IsTrue(sampler.TrySample(SharedMRParticipantId.User1,
            out HumanSnapshotData sample, out string reason), reason);
        Assert.AreEqual(1, source.HeadCalls);
        Assert.AreEqual(1, source.MiddleCalls);
        Assert.AreEqual(1, source.ThumbCalls);
        Assert.AreEqual(1, source.IndexCalls);
        Assert.AreEqual(source.Head, sample.HeadPosition);
        Assert.AreEqual(source.Middle, sample.MiddleProximalPosition);
        Assert.AreEqual(source.Thumb, sample.ThumbTipPosition);
        Assert.AreEqual(source.Index, sample.IndexTipPosition);
        Assert.AreEqual(Vector3.forward, sample.HeadForward);
        Assert.AreEqual(123UL, sample.SourceTimestampNs);
        Assert.AreEqual("user_1", sample.ParticipantId);
        Assert.AreEqual("unity_world_local/quest_test_1", sample.FrameId);
        Assert.IsTrue(Guid.TryParse(sample.FrameSession, out _));
        Assert.IsTrue(sample.SnapshotValid);
    }

    [TestCase("head")]
    [TestCase("middle")]
    [TestCase("thumb")]
    [TestCase("index")]
    public void A02_A03_A04_A05_A06_TrackingLossDoesNotReusePriorSample(string missing)
    {
        var source = new FakeSource();
        var clock = new FakeClock { Now = 100UL };
        var sampler = NewSampler(source, clock);
        Assert.IsTrue(sampler.TrySample(SharedMRParticipantId.User1, out _, out _));
        source.HeadValid = missing != "head";
        source.MiddleValid = missing != "middle";
        source.ThumbValid = missing != "thumb";
        source.IndexValid = missing != "index";
        clock.Now = 101UL;
        Assert.IsFalse(sampler.TrySample(SharedMRParticipantId.User1,
            out HumanSnapshotData rejected, out string reason));
        Assert.AreEqual("TrackingInvalid", reason);
        Assert.IsFalse(rejected.SnapshotValid);
        Assert.AreEqual(3UL, sampler.NextSequence);
    }

    [Test]
    public void A09_NonFiniteAndZeroForwardAreRejected()
    {
        var source = new FakeSource { Thumb = new Vector3(float.NaN, 0f, 0f) };
        var clock = new FakeClock { Now = 100UL };
        var sampler = NewSampler(source, clock);
        Assert.IsFalse(sampler.TrySample(SharedMRParticipantId.User1, out _, out string reason));
        Assert.AreEqual("NonFinitePose", reason);
        source.Thumb = Vector3.one;
        source.Forward = Vector3.zero;
        clock.Now++;
        Assert.IsFalse(sampler.TrySample(SharedMRParticipantId.User1, out _, out reason));
        Assert.AreEqual("HeadForwardInvalid", reason);
        source.Forward = new Vector3(float.PositiveInfinity, 0f, 0f);
        clock.Now++;
        Assert.IsFalse(sampler.TrySample(SharedMRParticipantId.User1, out _, out reason));
        Assert.AreEqual("NonFinitePose", reason);
    }

    [Test]
    public void A10_P05_ParticipantMismatchIsRejectedBeforeReadingSensors()
    {
        var source = new FakeSource();
        var sampler = NewSampler(source, new FakeClock { Now = 1UL });
        Assert.IsFalse(sampler.TrySample(SharedMRParticipantId.User2, out _, out string reason));
        Assert.AreEqual("ParticipantMismatch", reason);
        Assert.AreEqual(0, source.HeadCalls);
        Assert.AreEqual(1UL, sampler.NextSequence);
    }

    [Test]
    public void C01_C03_C04_S01_S02_S03_DuplicateAndRegressionDropWithAttemptGaps()
    {
        var clock = new FakeClock { Now = 100UL };
        var sampler = NewSampler(new FakeSource(), clock);
        Assert.IsTrue(sampler.TrySample(SharedMRParticipantId.User1, out HumanSnapshotData first, out _));
        Assert.AreEqual(1UL, first.Sequence);
        Assert.IsFalse(sampler.TrySample(SharedMRParticipantId.User1, out _, out string reason));
        Assert.AreEqual("TimestampNotIncreasing", reason);
        clock.Now = 99UL;
        Assert.IsFalse(sampler.TrySample(SharedMRParticipantId.User1, out _, out reason));
        Assert.AreEqual("TimestampNotIncreasing", reason);
        clock.Now = 101UL;
        Assert.IsTrue(sampler.TrySample(SharedMRParticipantId.User1, out HumanSnapshotData next, out _));
        Assert.AreEqual(4UL, next.Sequence);
        Assert.Greater(next.SourceTimestampNs, first.SourceTimestampNs);
    }

    [Test]
    public void C02_ClockConversionPreserves64BitRangeAndRejectsOverflow()
    {
        Assert.IsTrue(HumanSnapshotStopwatchClock.TryConvertTicks(0, 1, out ulong zero));
        Assert.AreEqual(0UL, zero);
        Assert.IsTrue(HumanSnapshotStopwatchClock.TryConvertTicks(1, 1000000000,
            out ulong one));
        Assert.AreEqual(1UL, one);
        Assert.IsTrue(HumanSnapshotStopwatchClock.TryConvertTicks(long.MaxValue, 1000000000,
            out ulong large));
        Assert.AreEqual((ulong)long.MaxValue, large);
        Assert.IsFalse(HumanSnapshotStopwatchClock.TryConvertTicks(long.MaxValue, 1,
            out _));
        Assert.IsFalse(HumanSnapshotStopwatchClock.TryConvertTicks(-1, 1, out _));
    }

    [Test]
    public void C05_C06_S04_FrameRolloverAndWriterRestartAreDistinct()
    {
        var source = new FakeSource();
        var clock = new FakeClock { Now = 1UL };
        var sampler = NewSampler(source, clock);
        Assert.IsTrue(sampler.TrySample(SharedMRParticipantId.User1, out HumanSnapshotData first, out _));
        sampler.InvalidateFrameRegistration();
        clock.Now = 2UL;
        Assert.IsTrue(sampler.TrySample(SharedMRParticipantId.User1, out HumanSnapshotData second, out _));
        Assert.AreNotEqual(first.FrameSession, second.FrameSession);
        Assert.AreEqual(first.WriterSession, second.WriterSession);
        Assert.AreEqual(2UL, second.Sequence);
        var restarted = NewSampler(source, new FakeClock { Now = 1UL });
        Assert.IsTrue(restarted.TrySample(SharedMRParticipantId.User1, out HumanSnapshotData restart, out _));
        Assert.AreNotEqual(second.WriterSession, restart.WriterSession);
        Assert.AreEqual(1UL, restart.Sequence);
    }

    [Test]
    public void FakeTransportAcceptsOnlyValidScopedSnapshotsAndCountsRejections()
    {
        var source = new FakeSource();
        var clock = new FakeClock { Now = 1UL };
        var sink = new FakeSink();
        var dispatcher = new HumanSnapshotDispatcher(SharedMRParticipantId.User2,
            NewSampler(source, clock, SharedMRParticipantId.User2), sink);
        Assert.IsTrue(dispatcher.TryProduce(SharedMRParticipantId.User2, out _));
        Assert.AreEqual("/share/users/user_2/human_snapshot", sink.Topic);
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual("user_2", sink.Last.ParticipantId);
        clock.Now = 2UL;
        source.IndexValid = false;
        Assert.IsFalse(dispatcher.TryProduce(SharedMRParticipantId.User2, out _));
        Assert.AreEqual(1, sink.Calls);
        Assert.AreEqual(1UL, dispatcher.InvalidCount);
        source.IndexValid = true;
        sink.Accept = false;
        clock.Now = 3UL;
        Assert.IsFalse(dispatcher.TryProduce(SharedMRParticipantId.User2, out _));
        Assert.AreEqual(2, sink.Calls);
        Assert.AreEqual(1UL, dispatcher.TransportRejectedCount);
        Assert.AreEqual(1UL, dispatcher.AcceptedCount);
        Assert.IsFalse(HumanSnapshotAuthority.CanPublish(false, true,
            SharedMRParticipantId.User1, ShareDeviceType.QuestStandalone,
            SharedUserRole.ManipulatorOperator, SharedMRRobotTarget.Amir));
        Assert.IsTrue(HumanSnapshotAuthority.CanPublish(true, true,
            SharedMRParticipantId.User1, ShareDeviceType.QuestStandalone,
            SharedUserRole.ManipulatorOperator, SharedMRRobotTarget.Amir));
        Assert.IsFalse(HumanSnapshotAuthority.CanPublish(true, true,
            SharedMRParticipantId.User1, ShareDeviceType.PCEditor,
            SharedUserRole.ManipulatorOperator, SharedMRRobotTarget.Amir));
        Assert.IsFalse(HumanSnapshotAuthority.CanPublish(true, true,
            SharedMRParticipantId.Unassigned, ShareDeviceType.QuestStandalone,
            SharedUserRole.ManipulatorOperator, SharedMRRobotTarget.Amir));
        Assert.IsFalse(HumanSnapshotAuthority.CanPublish(true, false,
            SharedMRParticipantId.User1, ShareDeviceType.QuestStandalone,
            SharedUserRole.ManipulatorOperator, SharedMRRobotTarget.Amir));
    }

    [Test]
    public void S06_User1AndUser2KeepIndependentWriterHistories()
    {
        var first = NewSampler(new FakeSource(), new FakeClock { Now = 5UL });
        var second = NewSampler(new FakeSource(), new FakeClock { Now = 5UL },
            SharedMRParticipantId.User2);
        Assert.IsTrue(first.TrySample(SharedMRParticipantId.User1, out HumanSnapshotData a, out _));
        Assert.IsTrue(second.TrySample(SharedMRParticipantId.User2, out HumanSnapshotData b, out _));
        Assert.AreEqual(1UL, a.Sequence);
        Assert.AreEqual(1UL, b.Sequence);
        Assert.AreNotEqual(a.WriterSession, b.WriterSession);
        Assert.AreNotEqual(a.FrameSession, b.FrameSession);
        Assert.AreEqual("user_1", a.ParticipantId);
        Assert.AreEqual("user_2", b.ParticipantId);
    }

    [Test]
    public void P01_ProducerPrefabIsAttachedAndDefaultDisabled()
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
            "Assets/Prefabs/PhotonSharedMR/NetworkUserAvatar.prefab");
        Assert.IsNotNull(prefab);
        Assert.IsNotNull(prefab.GetComponent<NetworkUserAvatar>());
        HumanSnapshotTelemetryProducer producer =
            prefab.GetComponent<HumanSnapshotTelemetryProducer>();
        Assert.IsNotNull(producer);
        Assert.IsFalse(producer.ProducerEnabled);
    }

    [Test]
    public void ResearchRawJointsReconstructOkamotoHandPointAfterTransport()
    {
        var sampler = NewSampler(new FakeSource(), new FakeClock { Now = 1UL });
        Assert.IsTrue(sampler.TrySample(SharedMRParticipantId.User1,
            out HumanSnapshotData sample, out _));
        Vector3 point = .5f * sample.MiddleProximalPosition
            + .25f * sample.ThumbTipPosition + .25f * sample.IndexTipPosition;
        Assert.AreEqual(new Vector3(3.5f, 5.5f, 7.5f), point);
    }
}
#endif
