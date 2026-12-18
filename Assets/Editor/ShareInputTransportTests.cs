#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RosMessageTypes.Std;
using Unity.Robotics.ROSTCPConnector;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class ShareInputTransportTests
{
    static readonly BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
    [SetUp] public void Reset() { RosTransportHooks.Reset(); ShareInputSession.Initialize(false); RosTopicProvider.SelectSoloMode(); }
    [TearDown] public void Cleanup() { RosTransportHooks.Reset(); ShareInputSession.Initialize(false); RosTopicProvider.SelectSoloMode(); }

    public static ShareInputProfile Profile(string quest="A") => new ShareInputProfile {
        testId="INPUT2X2-20261120_144300",stage="T1",quest=quest,
        serial=quest=="A"?"340YC10G7L02HH":"340YC10H0807SR",
        participant=quest=="A"?"User1":"User2",metaUsername=quest=="A"?"seki.lab":"Sir0_y_k",
        rosIp=quest=="A"?"192.168.11.47":"192.168.11.18",room="SHARE-MR-Room",armInputs=true
    };
    [TestCase("A","user_1","192.168.11.47")]
    [TestCase("B","user_2","192.168.11.18")]
    public void ProfilesBindConfirmedIdentityAndAllThreeTopics(string quest,string user,string ip)
    {
        var p=Profile(quest); Assert.IsTrue(p.Validate(out string reason),reason); Assert.AreEqual(ip,p.rosIp);
        Assert.IsTrue(PhotonSharedMRSessionSettings.TryGetRosUserId(p.Participant,out string actual)); Assert.AreEqual(user,actual);
        Assert.AreEqual("/share/users/"+user+"/palm_pose",RosTopicProvider.BuildSharedTopic(actual,RosInputTopicKey.PalmPose));
        Assert.AreEqual("/share/users/"+user+"/gripper_cmd",RosTopicProvider.BuildSharedTopic(actual,RosInputTopicKey.GripperCommand));
        Assert.AreEqual("/share/users/"+user+"/right_hand_mecanum_input",RosTopicProvider.BuildSharedTopic(actual,RosInputTopicKey.RightHandMecanumInput));
        p.rosIp=quest=="A"?"192.168.11.18":"192.168.11.47"; Assert.IsFalse(p.Validate(out _));
    }
    [Test] public void SoloWithUnjoinedBootstrapResolvesLegacyWithoutCreatingRunner()
    {
        var go=new GameObject("Solo fixture");
        try {
            var bootstrap=go.AddComponent<PhotonFusionSharedRoomBootstrap>(); bootstrap.autoJoinOnStart=false;
            Assert.IsTrue(RosTopicProvider.TryResolveTopic(RosInputTopicKey.PalmPose,"/palm_pose",out string topic,out _));
            Assert.AreEqual("/palm_pose",topic); Assert.IsFalse(bootstrap.RunnerExists);
            Assert.IsTrue(RosTopicProvider.CanPublish(RosInputTopicKey.GripperCommand,out _));
        } finally { UnityEngine.Object.DestroyImmediate(go); }
    }
    [Test] public void FailedSharedJoinDoesNotFallBackToOtherUsersOrLegacyTopics()
    {
        RosTopicProvider.SelectSharedMode();
        Assert.IsFalse(RosTopicProvider.TryResolveTopic(RosInputTopicKey.PalmPose,"/palm_pose",out string topic,out _));
        Assert.IsEmpty(topic);
        RosTopicProvider.ReleaseLocalState("SimulatedDisconnect");
        Assert.IsTrue(RosTopicProvider.SharedModeSelected);
        Assert.IsFalse(RosTopicProvider.CanPublish(RosInputTopicKey.RightHandMecanumInput,out _));
        RosTopicProvider.SelectSoloMode();
        Assert.IsTrue(RosTopicProvider.TryResolveTopic(RosInputTopicKey.PalmPose,"/palm_pose",out topic,out _));
    }
    [TestCase(false,true,true,false)]
    [TestCase(true,false,true,false)]
    [TestCase(true,true,false,false)]
    [TestCase(true,true,true,true)]
    public void DuplicateScanRejectsOnlyReadyActiveSameRoomConflict(bool ready,bool sameRunner,bool active,bool expected)
    {
        Assert.AreEqual(expected,RosInputAuthorization.RejectDuplicate(SharedMRParticipantId.User1,2,SharedMRParticipantId.User1,1,ready,sameRunner,active));
        Assert.IsFalse(RosInputAuthorization.RejectDuplicate(SharedMRParticipantId.User1,1,SharedMRParticipantId.User2,2,true,true,true));
        Assert.IsFalse(RosInputAuthorization.RejectDuplicate(SharedMRParticipantId.User1,1,SharedMRParticipantId.User1,2,true,true,true));
    }
    [Test] public void LocalAuthorityRoleAndTargetAreRequiredWithoutAnyRemoteReadinessInput()
    {
        var good=new RosInputAuthorization(true,true,true,true,SharedMRParticipantId.User1,SharedMRRobotTarget.Amir,SharedUserRole.ManipulatorOperator,false);
        Assert.IsTrue(good.CanPublish(true,out _));
        Assert.IsFalse(new RosInputAuthorization(true,true,true,false,SharedMRParticipantId.User1,SharedMRRobotTarget.Amir,SharedUserRole.ManipulatorOperator,false).CanPublish(true,out _));
        Assert.IsFalse(new RosInputAuthorization(true,true,true,true,SharedMRParticipantId.User1,SharedMRRobotTarget.Observer,SharedUserRole.ManipulatorOperator,false).CanPublish(true,out _));
        Assert.IsFalse(new RosInputAuthorization(true,true,true,true,SharedMRParticipantId.User1,SharedMRRobotTarget.Amir,SharedUserRole.Supervisor,false).CanPublish(true,out _));
        Assert.IsFalse(new RosInputAuthorization(true,true,true,true,SharedMRParticipantId.User1,SharedMRRobotTarget.Amir,SharedUserRole.ManipulatorOperator,true).CanPublish(true,out _));
    }
    [Test] public void WireTypesRemainEndpointCompatibleAndMecanumRejectsMalformedStops()
    {
        Ros2MessageRegistryCompatibility.EnsureRegistered();
        Assert.AreEqual("geometry_msgs/PoseStamped",MessageRegistry.GetRosMessageName<RosMessageTypes.Geometry.PoseStampedMsg>());
        Assert.AreEqual("std_msgs/String",MessageRegistry.GetRosMessageName<StringMsg>());
        Assert.AreEqual("std_msgs/Float32MultiArray",MessageRegistry.GetRosMessageName<Float32MultiArrayMsg>());
        Assert.IsTrue(ShareInputSession.ValidPayload(1,new StringMsg("open")));
        Assert.IsTrue(ShareInputSession.ValidPayload(1,new StringMsg("close")));
        Assert.IsFalse(ShareInputSession.ValidPayload(1,new StringMsg("toggle")));
        Assert.IsTrue(ShareInputSession.ValidPayload(2,Array(0,0,0,0)));
        Assert.IsTrue(ShareInputSession.ValidPayload(2,Array(1,.1f,-.2f,20)));
        Assert.IsFalse(ShareInputSession.ValidPayload(2,Array(0,.1f,0,0)));
        Assert.IsFalse(ShareInputSession.ValidPayload(2,Array(1,float.NaN,0,0)));
        Assert.IsFalse(ShareInputSession.ValidPayload(2,Array(1,0,0)));
    }
    static Float32MultiArrayMsg Array(params float[] values) => new Float32MultiArrayMsg { data=values };
    [Test] public void QueuedPalmSnapshotDoesNotChangeWhenSourceReusesItsMessage()
    {
        var source=new RosMessageTypes.Geometry.PoseStampedMsg(); source.header.frame_id="palm";
        source.header.stamp.sec=12; source.pose.position.x=1; source.pose.orientation.w=1;
        var snapshot=LocalRosInputPublisher.CopyPose(source);
        source.header.frame_id="changed"; source.header.stamp.sec=99; source.pose.position.x=7;
        Assert.AreEqual("palm",snapshot.header.frame_id); Assert.AreEqual(12,snapshot.header.stamp.sec); Assert.AreEqual(1,snapshot.pose.position.x);
    }
    [Test] public void RealSessionGateDropsEarlierEpochAndAllowsOnlyOwnedNeutralStopDuringPause()
    {
        var go=new GameObject("Permission transport fixture"); var ros=go.AddComponent<ROSConnection>();
        var connectionToken=new CancellationTokenSource();
        try {
            typeof(ROSConnection).GetField("m_TransportConnected",Hidden).SetValue(ros,true);
            typeof(ROSConnection).GetField("m_ProtocolConfirmed",Hidden).SetValue(ros,true);
            typeof(ROSConnection).GetField("m_ConnectionThreadCancellation",Hidden).SetValue(ros,connectionToken);
            typeof(ROSConnection).GetField("m_HasConnectionError",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,false);
            var profile=Profile(); profile.mode="Solo"; ros.RosIPAddress=profile.rosIp; ros.RosPort=profile.rosPort;
            ShareInputSession.Initialize(true); ShareInputSession.SetProfile(profile);
            ShareInputSession.Refresh(ros,true,true,1,1,false);
            var active=Array(1,.1f,0,0); long stamp=RosTransportHooks.Stamp("/amir/right_hand_mecanum_input");
            Assert.IsTrue(RosTransportHooks.CanWrite("/amir/right_hand_mecanum_input",active,stamp));
            var stageOnly=JsonUtility.FromJson<ShareInputProfile>(JsonUtility.ToJson(profile)); stageOnly.stage="T3";
            ShareInputSession.SetProfile(stageOnly); ShareInputSession.Refresh(ros,true,true,1,1,false);
            Assert.AreEqual(stamp,ShareInputSession.Epoch,"Changing only measurement stage cannot interrupt input");
            ShareInputSession.Refresh(ros,false,true,1,1,false);
            Assert.IsFalse(RosTransportHooks.CanWrite("/amir/right_hand_mecanum_input",active,stamp));
            Assert.IsTrue(RosTransportHooks.CanWrite("/amir/right_hand_mecanum_input",Array(0,0,0,0),stamp));
            Assert.IsFalse(RosTransportHooks.CanWrite("/share/users/user_2/right_hand_mecanum_input",Array(0,0,0,0),stamp));
            Assert.IsFalse(RosTransportHooks.CanEnqueue("/grasp_command",new StringMsg("close")));
            ShareInputSession.Refresh(ros,true,true,1,1,false);
            Assert.IsFalse(RosTransportHooks.CanWrite("/amir/right_hand_mecanum_input",active,stamp));
            Assert.IsTrue(RosTransportHooks.CanWrite("/amir/right_hand_mecanum_input",active,ShareInputSession.Epoch));
            ShareInputSession.Refresh(ros,true,true,1,1,false,true,false);
            Assert.IsFalse(RosTransportHooks.CanEnqueue("/amir/right_hand_mecanum_input",active),"Pending/failed session change must hold active input");
            Assert.IsTrue(RosTransportHooks.CanEnqueue("/amir/right_hand_mecanum_input",Array(0,0,0,0)),"The same authorized route still permits neutral STOP");
            ShareInputSession.Refresh(ros,true,true,1,1,true);
            Assert.IsFalse(RosTransportHooks.CanEnqueue("/amir/right_hand_mecanum_input",Array(0,0,0,0)));
        } finally {
            typeof(ROSConnection).GetField("m_ConnectionThreadCancellation",Hidden).SetValue(ros,null);
            connectionToken.Dispose(); UnityEngine.Object.DestroyImmediate(go);
        }
    }
    [Test] public void RouteStampedQueueDiscardsStaleActiveButKeepsAllowedStopAndUnmanagedMessages()
    {
        long currentEpoch=7; int writes=0,rejected=0;
        RosTransportHooks.AllowWire=(topic,message,stamp)=>topic=="/unmanaged" || stamp==currentEpoch || (message is Float32MultiArrayMsg a && ShareInputSession.IsStop(a));
        RosTransportHooks.Written=(topic,message)=>writes++; RosTransportHooks.Rejected=(topic,reason)=>rejected++;
        var sender=new TopicMessageSender("/share/users/user_1/right_hand_mecanum_input","std_msgs/Float32MultiArray",10);
        var queue=typeof(TopicMessageSender).GetMethod("Queue",Hidden,null,new[]{typeof(Message),typeof(long)},null);
        queue.Invoke(sender,new object[]{Array(1,.1f,0,0),6L}); queue.Invoke(sender,new object[]{Array(0,0,0,0),6L});
        using(var stream=new MemoryStream()) {
            sender.SendInternal(new MessageSerializer(),stream); Assert.AreEqual(0,stream.Length);
            sender.SendInternal(new MessageSerializer(),stream); Assert.Greater(stream.Length,0);
        }
        Assert.AreEqual(1,writes); Assert.AreEqual(1,rejected);
    }
    [Test] public void InvalidProfileAndMissingLocalAvatarFailClosedEvenForStop()
    {
        ShareInputSession.Initialize(true); var p=Profile(); ShareInputSession.SetProfile(p); RosTopicProvider.SelectSharedMode();
        ShareInputSession.Refresh(null,true,true,0,0,false);
        Assert.IsFalse(RosTransportHooks.CanEnqueue("/share/users/user_1/palm_pose",new RosMessageTypes.Geometry.PoseStampedMsg()));
        Assert.IsFalse(RosTransportHooks.CanEnqueue("/share/users/user_2/gripper_cmd",new StringMsg("close")));
        Assert.IsFalse(RosTransportHooks.CanEnqueue("/share/users/user_1/right_hand_mecanum_input",Array(0,0,0,0)));
        Assert.IsTrue(RosTransportHooks.CanEnqueue("/diagnostic",new StringMsg("unchanged")));
    }

    [UnityTest] public IEnumerator TcpReconnectRegistersEachTopicBeforePayloadOncePerConnection()
    {
        var endpoint=new Endpoint(); var go=new GameObject("Loopback ROS fixture"); var ros=go.AddComponent<ROSConnection>();
        bool priorIgnore=LogAssert.ignoreFailingMessages;
        // The deliberate peer close produces the connector's existing reconnect error log.
        LogAssert.ignoreFailingMessages=true;
        try {
            Ros2MessageRegistryCompatibility.EnsureRegistered(); ros.ConnectOnStart=false;
            ros.RosIPAddress="127.0.0.1"; ros.RosPort=endpoint.Port;
            ros.RegisterPublisher<StringMsg>("/share/users/user_1/gripper_cmd",10,false);
            ros.RegisterPublisher<Float32MultiArrayMsg>("/share/users/user_1/right_hand_mecanum_input",10,false);
            ros.RegisterPublisher<RosMessageTypes.Geometry.PoseStampedMsg>("/share/users/user_1/palm_pose",10,false);
            ros.Connect();
            DateTime deadline=DateTime.UtcNow.AddSeconds(12);
            while(!ros.ProtocolConfirmed && DateTime.UtcNow<deadline) { Pump(ros); yield return null; }
            Assert.IsTrue(ros.ProtocolConfirmed,"First loopback handshake");
            ros.RegisterPublisher<StringMsg>("/share/users/user_1/gripper_cmd",10,false);
            ros.TryPublish("/share/users/user_1/gripper_cmd",new StringMsg("open"));
            deadline=DateTime.UtcNow.AddSeconds(5);
            while(endpoint.Payloads<1 && DateTime.UtcNow<deadline) { Pump(ros); yield return null; }
            Assert.AreEqual(1,endpoint.Payloads); int firstEpoch=ros.ConnectionEpoch;
            endpoint.CloseCurrent();
            deadline=DateTime.UtcNow.AddSeconds(15);
            while((ros.ConnectionEpoch<=firstEpoch || !ros.ProtocolConfirmed) && DateTime.UtcNow<deadline) { Pump(ros); yield return null; }
            Assert.Greater(ros.ConnectionEpoch,firstEpoch,"Remote close must reconnect without reusing the old connection task");
            Assert.IsTrue(ros.ProtocolConfirmed);
            ros.TryPublish("/share/users/user_1/gripper_cmd",new StringMsg("close"));
            deadline=DateTime.UtcNow.AddSeconds(5);
            while(endpoint.Payloads<2 && DateTime.UtcNow<deadline) { Pump(ros); yield return null; }
            Assert.AreEqual(2,endpoint.Payloads);
            var frames=endpoint.Frames.ToArray();
            TestContext.Out.WriteLine("Loopback frames: "+string.Join(", ",frames.Select(f=>f.Connection+":"+f.Topic)));
            for(int connection=1;connection<=2;connection++) {
                var own=frames.Where(f=>f.Connection==connection).ToArray();
                var registrations=own.Where(f=>f.Topic=="__publish").ToArray();
                Assert.AreEqual(3,registrations.Length,"Exactly one registration per topic/connection");
                int firstPayload=System.Array.FindIndex(own,f=>f.Topic.StartsWith("/share/"));
                Assert.Greater(firstPayload,System.Array.FindLastIndex(own,f=>f.Topic=="__publish"));
                Assert.IsTrue(registrations.Any(f=>f.Json.Contains("geometry_msgs/PoseStamped")));
            }
            Assert.IsNull(endpoint.Error,endpoint.Error);
        } finally {
            ros.Disconnect(); endpoint.Dispose();
            // The writer task has no Unity synchronization-context dependency.
            bool stopped=ros.ConnectionCompletion.Wait(5000);
            UnityEngine.Object.DestroyImmediate(go); LogAssert.ignoreFailingMessages=priorIgnore;
            Assert.IsTrue(stopped,"Mock ROS writer cleanup");
        }
    }
    static void Pump(ROSConnection ros) => typeof(ROSConnection).GetMethod("Update",Hidden).Invoke(ros,null);
    sealed class Frame { public int Connection; public string Topic,Json; }
    sealed class Endpoint : IDisposable
    {
        readonly TcpListener listener; TcpClient current; volatile bool stopped;
        public readonly ConcurrentQueue<Frame> Frames=new ConcurrentQueue<Frame>();
        int payloads; public int Payloads=>Volatile.Read(ref payloads);
        public string Error; public int Port=>((IPEndPoint)listener.LocalEndpoint).Port;
        public Endpoint() { listener=new TcpListener(IPAddress.Loopback,0); listener.Start(); Task.Run((Action)Run); }
        void Run() {
            int connection=0;
            try { while(!stopped) {
                var client=listener.AcceptTcpClient(); current=client; connection++;
                try { using(client) using(var stream=client.GetStream()) {
                    using(var writer=new BinaryWriter(stream,Encoding.UTF8,true)) {
                        byte[] topic=Encoding.UTF8.GetBytes("__handshake");
                        byte[] json=Encoding.UTF8.GetBytes("{\"version\":\"v0.7.0\",\"metadata\":\"{\\\"protocol\\\":\\\"ROS2\\\"}\"}");
                        writer.Write(topic.Length); writer.Write(topic); writer.Write(json.Length); writer.Write(json); writer.Flush();
                    }
                    using(var reader=new BinaryReader(stream,Encoding.UTF8,true)) while(!stopped) {
                        int length=reader.ReadInt32(); if(length<0 || length>4096) throw new IOException("Invalid topic length");
                        string topic=Encoding.UTF8.GetString(ReadExact(reader,length)).TrimEnd('\0');
                        int size=reader.ReadInt32(); if(size<0 || size>65536) throw new IOException("Invalid payload length");
                        byte[] data=ReadExact(reader,size);
                        Frames.Enqueue(new Frame {Connection=connection,Topic=topic,Json=topic.StartsWith("__")?Encoding.UTF8.GetString(data):null});
                        if(topic.StartsWith("/share/")) Interlocked.Increment(ref payloads);
                    }
                } } catch(IOException) { } catch(ObjectDisposedException) { }
            } } catch(Exception ex) { if(!stopped) Error=ex.ToString(); }
        }
        static byte[] ReadExact(BinaryReader reader,int size) { byte[] bytes=reader.ReadBytes(size); if(bytes.Length!=size) throw new EndOfStreamException(); return bytes; }
        public void CloseCurrent() { current?.Close(); }
        public void Dispose() { stopped=true; current?.Close(); listener.Stop(); }
    }
}
#endif
