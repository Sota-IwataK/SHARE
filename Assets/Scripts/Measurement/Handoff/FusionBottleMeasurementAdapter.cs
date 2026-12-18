using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.XR;
#if FUSION_WEAVER && FUSION2
using Fusion;
using Fusion.Sockets;
#endif

namespace ShareMr.Measurement
{
    [DefaultExecutionOrder(31900),DisallowMultipleComponent]
    public sealed class FusionBottleMeasurementAdapter:
#if FUSION_WEAVER && FUSION2
        MonoBehaviour,INetworkRunnerCallbacks
#else
        MonoBehaviour
#endif
    {
        public BottleMeasurementPublisher publisher;
#if FUSION_WEAVER && FUSION2
        public NetworkRunner boundRunner;
#endif
        public NetworkUserAvatar operatorAUser1;
        public NetworkedSharedSceneObject targetBottle;
        public Transform centerEye,trackingOrigin;
        public string expectedAvatarNetworkId="",expectedBottleNetworkId="",expectedOwner="",expectedRoom="";
        public string[] measurementRecipientOwners=new string[0];
        public bool referenceBindingConfirmed=false,bottleBindingConfirmed=false,worldMappingConfirmed=false,clockEpochConfirmed=false;
        public string BindingStatus {get;private set;}="OFF";
        public bool EpochRestartRequired {get;private set;}
        public string EpochProposalSession {get;private set;}
        public string EpochProposalClock {get;private set;}
        public long SourceSamples {get;private set;}
        public long MetadataSentBytes {get;private set;}
        public long MetadataReceivedBytes {get;private set;}
        public long MetadataSendCalls {get;private set;}
        public long MetadataReceiveCallbacks {get;private set;}
        private bool armed;
#if FUSION_WEAVER && FUSION2
        private NetworkRunner globalOwner;
        private FusionMeasurementTickRelay tickRelay;
#endif
        private long sourceSequence;
        private double nextSource,lastSourceTime=double.NaN;
        private string frozenBinding;
        private Vector3 originPosition,originScale;
        private Quaternion originRotation;
        private readonly List<XRInputSubsystem> xr=new List<XRInputSubsystem>();
        private MetadataSequenceGate receiveGate=new MetadataSequenceGate();
        private MeasurementClockGuard clockGuard=new MeasurementClockGuard();
        private static double Monotonic=>(double)System.Diagnostics.Stopwatch.GetTimestamp()/System.Diagnostics.Stopwatch.Frequency;
#if FUSION_WEAVER && FUSION2
        private const ulong Channel=0x534D524D45544131UL;
        private bool RoomReady=>boundRunner!=null&&boundRunner.IsRunning&&boundRunner.GameMode==GameMode.Shared&&boundRunner.SessionInfo!=null&&boundRunner.SessionInfo.IsValid&&boundRunner.SessionInfo.Name==expectedRoom;
        public double SharedNetworkTime()=>RoomReady&&clockEpochConfirmed&&!EpochRestartRequired?(double)boundRunner.SimulationTime:double.NaN;
#else
        public double SharedNetworkTime()=>double.NaN;
#endif
        private void LateUpdate()
        {
            if(publisher==null||!publisher.measurementEnabled){Disarm("measurement_off");return;}
            publisher.SharedNetworkTime=SharedNetworkTime;
            if(EpochRestartRequired){publisher.Invalidate("new_session_clock_epoch_required");return;}
#if FUSION_WEAVER && FUSION2
            if(!RoomReady){if(armed)RequireEpoch("room_left_or_changed");else publisher.Invalidate("room_not_running");return;}
            if(!ValidateBindings(out string reason)){publisher.Invalidate(reason);BindingStatus="N/A:"+reason;if(armed)RequireEpoch("binding_changed:"+reason);return;}
            string fingerprint=BindingFingerprint();
            if(armed&&fingerprint!=frozenBinding){RequireEpoch("binding_identity_changed");return;}
            if(!armed){
                if(globalOwner!=null&&globalOwner!=boundRunner&&globalOwner.IsRunning){publisher.Invalidate("previous_runner_still_running");return;}
                frozenBinding=fingerprint;armed=true;boundRunner.AddCallbacks(this);
                if(globalOwner!=boundRunner||tickRelay==null){tickRelay=boundRunner.gameObject.AddComponent<FusionMeasurementTickRelay>();tickRelay.owner=this;boundRunner.AddGlobal(tickRelay);globalOwner=boundRunner;}
                RememberOrigin();SubsystemManager.GetSubsystems(xr);foreach(var system in xr)system.trackingOriginUpdated+=OriginChanged;
                BindingStatus="ARMED:explicit_owner_network_ids_verified";
            }
            if(trackingOrigin.position!=originPosition||trackingOrigin.rotation!=originRotation||trackingOrigin.lossyScale!=originScale){RequireEpoch("tracking_origin_changed");return;}
            if(!clockGuard.Observe(SharedNetworkTime(),Monotonic,publisher.maxAgeSeconds)){
                publisher.Invalidate(clockGuard.Reason);if(clockGuard.EpochRequired)RequireEpoch(clockGuard.Reason);
            }
#else
            publisher.Invalidate("fusion_unavailable");
#endif
        }
#if FUSION_WEAVER && FUSION2
        private bool ValidateBindings(out string reason)
        {
            reason="";
            if(!referenceBindingConfirmed||!bottleBindingConfirmed||!worldMappingConfirmed||!clockEpochConfirmed){reason="unconfirmed_reference_bottle_world_or_clock_epoch";return false;}
            if(operatorAUser1==null||targetBottle==null||operatorAUser1.Object==null||targetBottle.Object==null||!operatorAUser1.Object.IsValid||!targetBottle.Object.IsValid||!operatorAUser1.IsNetworkStateReady){reason="avatar_or_bottle_unavailable";return false;}
            if(operatorAUser1.Runner!=boundRunner||targetBottle.Runner!=boundRunner||operatorAUser1.ParticipantId!=SharedMRParticipantId.User1){reason="wrong_runner_or_user1";return false;}
            if(operatorAUser1.Object.Id.ToString()!=expectedAvatarNetworkId||targetBottle.Object.Id.ToString()!=expectedBottleNetworkId||operatorAUser1.Object.InputAuthority.ToString()!=expectedOwner||operatorAUser1.Object.InputAuthority==PlayerRef.None){reason="owner_network_id_mismatch";return false;}
            if(publisher.renderedBottle!=targetBottle.transform||trackingOrigin==null){reason="exact_render_pivot_or_origin_required";return false;}
            if(!Unit(trackingOrigin.lossyScale)){reason="nonunit_xr_origin_scale";return false;}
            if(publisher.observer==Observer.A){
                if(centerEye==null||centerEye!=NetworkUserAvatar.LocalViewTransform||operatorAUser1!=NetworkUserAvatar.Local||!operatorAUser1.Object.HasInputAuthority||operatorAUser1.Object.InputAuthority!=boundRunner.LocalPlayer||!Unit(centerEye.lossyScale)){reason="local_center_eye_owner_binding_invalid";return false;}
            }else if(operatorAUser1==NetworkUserAvatar.Local||operatorAUser1.Object.InputAuthority==boundRunner.LocalPlayer){reason="b_user1_is_local_not_remote";return false;}
            foreach(string id in new[]{publisher.sessionId,publisher.sourceId,publisher.bottleId,publisher.referenceId,publisher.clockId,expectedRoom})if(string.IsNullOrWhiteSpace(id)){reason="explicit_ids_required";return false;}
            return true;
        }
        private string BindingFingerprint()=>string.Join("|",new[]{publisher.sessionId,publisher.sourceId,publisher.bottleId,publisher.referenceId,publisher.clockId,expectedRoom,expectedOwner,expectedAvatarNetworkId,expectedBottleNetworkId,
            UnityObjectIdentity.DiagnosticId(operatorAUser1),UnityObjectIdentity.DiagnosticId(targetBottle),publisher.observer.ToString()});
        internal void AfterSourceTick()
        {
            GuardSourceCallback(CaptureAndSendSource);
        }
        // Measurement exceptions must never escape into the runner's simulation callback.
        private void GuardSourceCallback(Action sourceUpdate)
        {
            try { sourceUpdate(); }
            catch(Exception error) {
                BindingStatus="N/A:measurement_callback_error:"+error.GetType().Name;
                if(publisher!=null)publisher.Invalidate("measurement_callback_error:"+error.GetType().Name);
            }
        }
        private void CaptureAndSendSource()
        {
            if(!armed||publisher==null||!publisher.measurementEnabled||publisher.observer!=Observer.A||EpochRestartRequired||boundRunner==null||!boundRunner.IsForward)return;
            if(!RoomReady||!ValidateBindings(out string reason)){publisher.Invalidate("source_binding_unavailable");return;}
            double now=SharedNetworkTime();
            if(!clockGuard.Observe(now,Monotonic,publisher.maxAgeSeconds)){publisher.Invalidate(clockGuard.Reason);if(clockGuard.EpochRequired)RequireEpoch(clockGuard.Reason);return;}
            if(now+boundRunner.DeltaTime*.01<nextSource)return;
            nextSource=nextSource<=0?now+.1:nextSource+(Math.Max(0,Math.Floor((now-nextSource)/.1))+1)*.1;
            if(MetadataSequenceGate.Finite(lastSourceTime)&&now<=lastSourceTime){RequireEpoch("source_clock_not_advancing");return;}
            string tracking=ReadTracking();
            var metadata=new MeasurementMetadata{session=publisher.sessionId,source=publisher.sourceId,bottle=publisher.bottleId,reference=publisher.referenceId,clock=publisher.clockId,room=expectedRoom,
                avatarNetworkId=expectedAvatarNetworkId,bottleNetworkId=expectedBottleNetworkId,owner=expectedOwner,sequence=++sourceSequence,sampleTime=now,tracking=tracking,
                hmdWorldPosition=centerEye.position,hmdWorldRotation=centerEye.rotation,networkWorldPosition=targetBottle.NetworkPosition,networkWorldRotation=targetBottle.NetworkRotation};
            if(!MetadataSequenceGate.Finite(metadata.hmdWorldPosition)||!MetadataSequenceGate.Finite(metadata.networkWorldPosition)||!MetadataSequenceGate.Rotation(metadata.hmdWorldRotation)||!MetadataSequenceGate.Rotation(metadata.networkWorldRotation)){publisher.Invalidate("source_pose_invalid");return;}
            lastSourceTime=now;SourceSamples++;
            if(tracking!="tracked")publisher.Invalidate("tracking_"+tracking);
            publisher.SubmitSourceSample(metadata.ToSample(ReferenceKind.LocalHmd));
            byte[] data=Encoding.UTF8.GetBytes(JsonUtility.ToJson(metadata));
            if(data.Length>16384){publisher.Invalidate("metadata_payload_too_large");return;}
            foreach(var player in boundRunner.ActivePlayers)if(player!=boundRunner.LocalPlayer&&Array.IndexOf(measurementRecipientOwners,player.ToString())>=0){boundRunner.SendReliableDataToPlayer(player,ReliableKey.FromULongs(Channel,(ulong)metadata.sequence),data);MetadataSendCalls++;MetadataSentBytes+=data.Length;}
        }
        public void OnReliableDataReceived(NetworkRunner runner,PlayerRef player,ReliableKey key,ArraySegment<byte> data)
        {
            if(!armed||publisher==null||!publisher.measurementEnabled||publisher.observer!=Observer.B||EpochRestartRequired||runner!=boundRunner)return;
            key.GetUlongs(out ulong channel,out ulong sequence);
            if(channel!=Channel)return;
            MetadataReceiveCallbacks++;
            if(!RoomReady||!ValidateBindings(out string reason)){publisher.Invalidate("receive_binding_unavailable");return;}
            if(data.Array==null||data.Count<=0||data.Count>16384){publisher.Invalidate("invalid_metadata_length");return;}
            try{
                var metadata=JsonUtility.FromJson<MeasurementMetadata>(Encoding.UTF8.GetString(data.Array,data.Offset,data.Count));
                if(metadata==null||metadata.sequence<0||(ulong)metadata.sequence!=sequence){publisher.Invalidate("metadata_key_sequence_mismatch");return;}
                if(!receiveGate.Accept(metadata,publisher,expectedRoom,expectedAvatarNetworkId,expectedBottleNetworkId,expectedOwner,player.ToString())){if(receiveGate.Reason!="duplicate")publisher.Invalidate(receiveGate.Reason);return;}
                MetadataReceivedBytes+=data.Count;
                if(metadata.tracking!="tracked")publisher.Invalidate("tracking_"+metadata.tracking);
                // Exact source payload, verified to belong to the bound remote User1. No local camera access here.
                publisher.SubmitSourceSample(metadata.ToSample(ReferenceKind.ReceivedUser1Hmd));
            }catch(Exception){publisher.Invalidate("metadata_decode_failed");}
        }
        public void OnPlayerLeft(NetworkRunner r,PlayerRef player){if(r==boundRunner&&player.ToString()==expectedOwner)RequireEpoch("user1_left");}
        public void OnDisconnectedFromServer(NetworkRunner r,NetDisconnectReason why){if(r==boundRunner)RequireEpoch("disconnected");}
        public void OnShutdown(NetworkRunner r,ShutdownReason why){if(r==boundRunner)RequireEpoch("room_shutdown");}
        public void OnPlayerJoined(NetworkRunner r,PlayerRef p){} public void OnConnectedToServer(NetworkRunner r){}
        public void OnConnectFailed(NetworkRunner r,NetAddress a,NetConnectFailedReason why){} public void OnConnectRequest(NetworkRunner r,NetworkRunnerCallbackArgs.ConnectRequest q,byte[] t){}
        public void OnCustomAuthenticationResponse(NetworkRunner r,Dictionary<string,object> data){} public void OnHostMigration(NetworkRunner r,HostMigrationToken t){}
        public void OnInput(NetworkRunner r,NetworkInput i){} public void OnInputMissing(NetworkRunner r,PlayerRef p,NetworkInput i){}
        public void OnObjectEnterAOI(NetworkRunner r,NetworkObject o,PlayerRef p){} public void OnObjectExitAOI(NetworkRunner r,NetworkObject o,PlayerRef p){}
        public void OnReliableDataProgress(NetworkRunner r,PlayerRef p,ReliableKey k,float x){} public void OnSceneLoadDone(NetworkRunner r){} public void OnSceneLoadStart(NetworkRunner r){}
        public void OnSessionListUpdated(NetworkRunner r,List<SessionInfo> s){} public void OnUserSimulationMessage(NetworkRunner r,SimulationMessagePtr m){}
#endif
        private static bool Unit(Vector3 s)=>Math.Abs(s.x-1)<1e-5&&Math.Abs(s.y-1)<1e-5&&Math.Abs(s.z-1)<1e-5;
        private static string ReadTracking()
        {
            var device=InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
            if(!device.TryGetFeatureValue(CommonUsages.isTracked,out bool tracked))return "unknown";
            if(!tracked)return "lost";
            if(!device.TryGetFeatureValue(CommonUsages.trackingState,out InputTrackingState flags))return "unknown";
            return (flags&(InputTrackingState.Position|InputTrackingState.Rotation))==(InputTrackingState.Position|InputTrackingState.Rotation)?"tracked":"limited";
        }
        private void RememberOrigin(){originPosition=trackingOrigin.position;originRotation=trackingOrigin.rotation;originScale=trackingOrigin.lossyScale;}
        private void OriginChanged(XRInputSubsystem s){RequireEpoch("xr_origin_reset");}
        private void RequireEpoch(string reason)
        {
            if(publisher==null||!publisher.measurementEnabled)return;
            EpochRestartRequired=true;EpochProposalSession=Guid.NewGuid().ToString("N");EpochProposalClock=Guid.NewGuid().ToString("N");
            BindingStatus="N/A:"+reason+";new_session_clock_and_recorder_required";publisher.Invalidate(reason);Disarm(reason);
        }
        public void ResetEpochAfterRecorderRestart(string newSession,string newClock)
        {
            if(publisher==null)throw new InvalidOperationException("Bind publisher");
            publisher.ResetForNewEpoch(newSession,newClock);Disarm("epoch_reset");EpochRestartRequired=false;sourceSequence=0;lastSourceTime=double.NaN;nextSource=0;
            receiveGate=new MetadataSequenceGate();clockGuard=new MeasurementClockGuard();frozenBinding=null;clockEpochConfirmed=false;
        }
        private void Disarm(string reason)
        {
#if FUSION_WEAVER && FUSION2
            if(armed&&boundRunner!=null)boundRunner.RemoveCallbacks(this);
#endif
            foreach(var system in xr)system.trackingOriginUpdated-=OriginChanged;xr.Clear();armed=false;
            if(publisher!=null)publisher.Invalidate(reason);
        }
        private void OnDisable(){Disarm("adapter_disabled");}
        private void OnApplicationPause(bool paused){if(paused&&publisher!=null&&publisher.measurementEnabled)RequireEpoch("application_paused");}
    }
}
