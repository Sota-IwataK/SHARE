#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using ShareMr.Measurement;
using UnityEngine;

public sealed class ShareMrHandoffTests
{
    private GameObject root;
    private BottleMeasurementPublisher publisher;
    private static double MonoNow=>(double)System.Diagnostics.Stopwatch.GetTimestamp()/System.Diagnostics.Stopwatch.Frequency;
    [SetUp] public void Setup(){root=new GameObject("handoff-synthetic");publisher=root.AddComponent<BottleMeasurementPublisher>();publisher.sessionId="synthetic-session";publisher.sourceId="synthetic-source";publisher.bottleId="synthetic-bottle";publisher.referenceId="synthetic-A";publisher.clockId="synthetic-clock";}
    [TearDown] public void Cleanup(){UnityEngine.Object.DestroyImmediate(root);}
    private BottleSample Sample(long seq=1,double time=10)=>new BottleSample{SessionId=publisher.sessionId,SourceId=publisher.sourceId,BottleId=publisher.bottleId,ReferenceId=publisher.referenceId,ClockId=publisher.clockId,
        Sequence=seq,SampleTime=time,ReferenceKind=publisher.observer==Observer.A?ReferenceKind.LocalHmd:ReferenceKind.ReceivedUser1Hmd,Tracking="tracked",HmdWorldPosition=new Vector3(2,1,3),HmdWorldRotation=Quaternion.identity,NetworkWorldPosition=new Vector3(2,1,5)};
    [Serializable] private sealed class Result {public bool network_valid,render_valid;public double network_x_m,network_y_m,network_z_m,network_distance_m;public string reason;public long source_sequence,received_updates_total,new_source_sequences;}
    private Result Json(double shared=10.01){publisher.SharedNetworkTime=()=>shared;return JsonUtility.FromJson<Result>(publisher.CreateJsonForVerification(MonoNow));}
    [Test] public void OffHasNoRosOrMetadataActivity()
    {
        var adapter=root.AddComponent<FusionBottleMeasurementAdapter>();adapter.publisher=publisher;
        Assert.IsFalse(publisher.SubmitSourceSample(Sample()));Assert.IsNull(publisher.CreateJsonForVerification(MonoNow));
        typeof(BottleMeasurementPublisher).GetMethod("LateUpdate",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(publisher,null);
        typeof(FusionBottleMeasurementAdapter).GetMethod("LateUpdate",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(adapter,null);
        Assert.AreEqual(0,publisher.RegistrationCount);Assert.AreEqual(0,publisher.PublishCount);Assert.AreEqual(0,adapter.MetadataSendCalls);Assert.AreEqual(0,adapter.MetadataReceiveCallbacks);
        Assert.IsNaN(adapter.SharedNetworkTime());Assert.IsNull(root.GetComponent<Unity.Robotics.ROSTCPConnector.ROSConnection>());
    }
    [TestCase(0f)] [TestCase(90f)] public void HeadInverseRotation(float yaw)
    {
        publisher.measurementEnabled=true;var s=Sample();s.HmdWorldRotation=Quaternion.Euler(0,yaw,0);s.NetworkWorldPosition=s.HmdWorldPosition+s.HmdWorldRotation*new Vector3(.3f,-.2f,2f);
        Assert.IsTrue(publisher.SubmitSourceSample(s));var d=Json();Assert.IsTrue(d.network_valid);Assert.AreEqual(.3,d.network_x_m,1e-5);Assert.AreEqual(-.2,d.network_y_m,1e-5);Assert.AreEqual(2,d.network_z_m,1e-5);
    }
    [Test] public void DifferentWorldOriginAndRotationPreserveHeadRelativePose()
    {
        publisher.measurementEnabled=true;var s=Sample();Quaternion frame=Quaternion.Euler(20,80,-30);Vector3 shift=new Vector3(30,-2,7);
        s.HmdWorldPosition=frame*s.HmdWorldPosition+shift;s.NetworkWorldPosition=frame*s.NetworkWorldPosition+shift;s.HmdWorldRotation=frame*s.HmdWorldRotation;
        Assert.IsTrue(publisher.SubmitSourceSample(s));var d=Json();Assert.AreEqual(2,d.network_z_m,1e-5);Assert.AreEqual(0,d.network_x_m,1e-5);
    }
    [TestCase(90f,0f,0f)] [TestCase(0f,90f,0f)] [TestCase(0f,0f,90f)]
    public void HeadYawPitchRollUseTheSameInverseBasis(float pitch,float yaw,float roll)
    {
        publisher.measurementEnabled=true;var s=Sample();s.HmdWorldRotation=Quaternion.Euler(pitch,yaw,roll);
        s.NetworkWorldPosition=s.HmdWorldPosition+s.HmdWorldRotation*new Vector3(.3f,.4f,2f);
        publisher.SubmitSourceSample(s);var d=Json();Assert.AreEqual(.3,d.network_x_m,1e-5);Assert.AreEqual(.4,d.network_y_m,1e-5);Assert.AreEqual(2,d.network_z_m,1e-5);
    }
    [Test] public void DuplicateAndRegressionDoNotRefreshOrClearGuard()
    {
        publisher.measurementEnabled=true;Assert.IsTrue(publisher.SubmitSourceSample(Sample(5)));Assert.IsFalse(publisher.SubmitSourceSample(Sample(5)));Assert.AreEqual(1,publisher.UpdatesTotal);
        publisher.Invalidate("tracking_lost");Assert.IsFalse(publisher.SubmitSourceSample(Sample(4,9)));Assert.AreEqual(1,publisher.UpdatesTotal);Assert.IsFalse(Json().network_valid);
        Assert.IsTrue(publisher.SubmitSourceSample(Sample(6,10.1)));Assert.IsTrue(Json(10.11).network_valid);
    }
    [Test] public void SameKeyMutationIsRejected()
    {
        publisher.measurementEnabled=true;publisher.SubmitSourceSample(Sample());var altered=Sample();altered.NetworkWorldPosition+=Vector3.one;
        Assert.IsFalse(publisher.SubmitSourceSample(altered));StringAssert.Contains("mutated",Json().reason);
    }
    [Test] public void StaleClockStoppedAndTrackingLossAreNa()
    {
        publisher.measurementEnabled=true;publisher.SubmitSourceSample(Sample());Assert.IsFalse(Json(11).network_valid);
        var s=Sample(2,11);s.Tracking="lost";publisher.SubmitSourceSample(s);Assert.IsFalse(Json(11.01).network_valid);
        var guard=new MeasurementClockGuard();Assert.IsTrue(guard.Observe(10,0,.5));Assert.IsTrue(guard.Observe(10,.4,.5));Assert.IsFalse(guard.Observe(10,.6,.5));Assert.IsTrue(guard.EpochRequired);
    }
    [Test] public void BRejectsOwnHeadAndIdsMustMatch()
    {
        publisher.observer=Observer.B;publisher.measurementEnabled=true;var s=Sample();s.ReferenceKind=ReferenceKind.LocalHmd;Assert.IsFalse(publisher.SubmitSourceSample(s));
        s=Sample();s.BottleId="other";Assert.IsFalse(publisher.SubmitSourceSample(s));Assert.AreEqual(0,publisher.UpdatesTotal);
        s=Sample();Assert.IsTrue(publisher.SubmitSourceSample(s));Assert.IsTrue(Json().network_valid);
    }
    [Test] public void OffOnNeedsNewSampleAndNewEpochIsExplicit()
    {
        publisher.measurementEnabled=true;publisher.SubmitSourceSample(Sample(5));Json();publisher.measurementEnabled=false;Assert.IsNull(publisher.CreateJsonForVerification(MonoNow));
        publisher.measurementEnabled=true;Assert.IsFalse(publisher.SubmitSourceSample(Sample(5)));Assert.IsFalse(Json().network_valid);
        publisher.measurementEnabled=false;publisher.ResetForNewEpoch("new-session","new-clock");publisher.measurementEnabled=true;Assert.IsTrue(publisher.SubmitSourceSample(Sample(1,1)));Assert.IsTrue(Json(1.01).network_valid);
    }
    private ShareMr.Measurement.MeasurementMetadata Metadata()=>new ShareMr.Measurement.MeasurementMetadata{session=publisher.sessionId,source=publisher.sourceId,bottle=publisher.bottleId,reference=publisher.referenceId,clock=publisher.clockId,
        room="room",avatarNetworkId="avatar-42",bottleNetworkId="bottle-17",owner="owner-1",sequence=5,sampleTime=10,tracking="tracked",hmdWorldPosition=new Vector3(2,1,3),hmdWorldRotation=Quaternion.identity,networkWorldPosition=new Vector3(2,1,5),networkWorldRotation=Quaternion.identity};
    [Test] public void MetadataPreservesAtomicTimeSequencePoseAcrossCodec()
    {
        var source=Metadata();var received=JsonUtility.FromJson<ShareMr.Measurement.MeasurementMetadata>(JsonUtility.ToJson(source));var gate=new MetadataSequenceGate();
        string output=ShareMrHandoffIntegration.Output();Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"fixture_metadata.json"),JsonUtility.ToJson(source));
        Assert.IsTrue(gate.Accept(received,publisher,"room","avatar-42","bottle-17","owner-1","owner-1"));
        var sample=received.ToSample(ReferenceKind.ReceivedUser1Hmd);Assert.AreEqual(source.sampleTime,sample.SampleTime);Assert.AreEqual(source.sequence,sample.Sequence);Assert.AreEqual(source.hmdWorldPosition,sample.HmdWorldPosition);
        Assert.IsFalse(gate.Accept(received,publisher,"room","avatar-42","bottle-17","owner-1","owner-1"));Assert.AreEqual("duplicate",gate.Reason);
    }
    [Test] public void MeasurementExceptionCannotEscapeIntoSimulationCallback()
    {
#if FUSION_WEAVER && FUSION2
        publisher.measurementEnabled=true;publisher.SubmitSourceSample(Sample());
        var adapter=root.AddComponent<FusionBottleMeasurementAdapter>();adapter.publisher=publisher;
        Action failingTransport=()=>{throw new InvalidOperationException("synthetic transport failure");};
        Assert.DoesNotThrow(()=>typeof(FusionBottleMeasurementAdapter).GetMethod("GuardSourceCallback",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(adapter,new object[]{failingTransport}));
        Assert.IsFalse(Json().network_valid);StringAssert.Contains("measurement_callback_error",adapter.BindingStatus);
        Assert.AreEqual(0,adapter.MetadataSendCalls);
#endif
    }
    [Test] public void WrongMetadataOwnerBottleOrRoomAreRejected()
    {
        foreach(string kind in new[]{"owner","bottle","room"}){var gate=new MetadataSequenceGate();var m=Metadata();if(kind=="owner")m.owner="other";if(kind=="bottle")m.bottleNetworkId="other";if(kind=="room")m.room="other";
            Assert.IsFalse(gate.Accept(m,publisher,"room","avatar-42","bottle-17","owner-1","owner-1"));}
    }
    [Test] public void ClockWrapAndRoomUnavailabilityRequireEpochOrNa()
    {
        var clock=new MeasurementClockGuard();clock.Observe(100,0,.5);Assert.IsFalse(clock.Observe(1,.1,.5));Assert.IsTrue(clock.EpochRequired);
        var adapter=root.AddComponent<FusionBottleMeasurementAdapter>();adapter.publisher=publisher;Assert.IsNaN(adapter.SharedNetworkTime());Assert.AreEqual(0,adapter.SourceSamples);
    }
    [Test] public void RoomShutdownRequiresNewIdsBeforeRestart()
    {
        publisher.measurementEnabled=true;var adapter=root.AddComponent<FusionBottleMeasurementAdapter>();adapter.publisher=publisher;
#if FUSION_WEAVER && FUSION2
        adapter.OnShutdown(null,Fusion.ShutdownReason.Ok);
        Assert.IsTrue(adapter.EpochRestartRequired);Assert.IsNotEmpty(adapter.EpochProposalClock);
        publisher.measurementEnabled=false;adapter.ResetEpochAfterRecorderRestart("fresh-session","fresh-clock");Assert.IsFalse(adapter.EpochRestartRequired);Assert.IsFalse(adapter.clockEpochConfirmed);
#endif
        Assert.IsNaN(adapter.SharedNetworkTime());
    }
    [Test] public void ExportFlatProtocolFixtureAndCommonSourcePair()
    {
        string output=ShareMrHandoffIntegration.Output();Directory.CreateDirectory(output);
        publisher.measurementEnabled=true;var render=new GameObject("fixture-render-root");render.transform.position=new Vector3(2,1,5.1f);publisher.renderedBottle=render.transform;
        try{
            var s=Sample();Assert.IsTrue(publisher.SubmitSourceSample(s));publisher.SharedNetworkTime=()=>10.01;string a=publisher.CreateJsonForVerification(MonoNow);
            File.WriteAllText(Path.Combine(output,"fixture_a.json"),a);
            var other=new GameObject("fixture-B");try{var b=other.AddComponent<BottleMeasurementPublisher>();b.observer=Observer.B;b.measurementEnabled=true;
                b.sessionId=publisher.sessionId;b.sourceId=publisher.sourceId;b.bottleId=publisher.bottleId;b.referenceId=publisher.referenceId;b.clockId=publisher.clockId;b.renderedBottle=render.transform;
                s.ReferenceKind=ReferenceKind.ReceivedUser1Hmd;Assert.IsTrue(b.SubmitSourceSample(s));b.SharedNetworkTime=()=>10.02;
                File.WriteAllText(Path.Combine(output,"fixture_b.json"),b.CreateJsonForVerification(MonoNow));
            }finally{UnityEngine.Object.DestroyImmediate(other);}
        }finally{UnityEngine.Object.DestroyImmediate(render);}
    }
}
#endif
