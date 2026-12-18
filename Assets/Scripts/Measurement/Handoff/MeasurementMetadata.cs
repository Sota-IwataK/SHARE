using System;
using UnityEngine;

namespace ShareMr.Measurement
{
    [Serializable] public sealed class MeasurementMetadata
    {
        public string magic="SHARE_MR_ATOMIC_SOURCE_V1",session,source,bottle,reference,clock,room,avatarNetworkId,bottleNetworkId,owner;
        public long sequence;
        public double sampleTime;
        public string tracking;
        public Vector3 hmdWorldPosition,networkWorldPosition;
        public Quaternion hmdWorldRotation,networkWorldRotation;
        public BottleSample ToSample(ReferenceKind kind)=>new BottleSample{SessionId=session,SourceId=source,BottleId=bottle,ReferenceId=reference,ClockId=clock,
            Sequence=sequence,SampleTime=sampleTime,Tracking=tracking,ReferenceKind=kind,HmdWorldPosition=hmdWorldPosition,HmdWorldRotation=hmdWorldRotation,NetworkWorldPosition=networkWorldPosition};
    }
    public sealed class MetadataSequenceGate
    {
        private long sequence=-1;private double time=double.NaN;private string lastJson;
        public string Reason {get;private set;}="no_sample";
        public bool Accept(MeasurementMetadata m,BottleMeasurementPublisher p,string room,string avatar,string bottle,string owner,string sender)
        {
            if(m==null||m.magic!="SHARE_MR_ATOMIC_SOURCE_V1")return Reject("invalid_metadata");
            if(m.session!=p.sessionId||m.source!=p.sourceId||m.bottle!=p.bottleId||m.reference!=p.referenceId||m.clock!=p.clockId)return Reject("metadata_id_mismatch");
            if(m.room!=room||m.avatarNetworkId!=avatar||m.bottleNetworkId!=bottle||m.owner!=owner||sender!=owner)return Reject("metadata_owner_or_binding_mismatch");
            if(m.sequence<0||!Finite(m.sampleTime)||!Finite(m.hmdWorldPosition)||!Finite(m.networkWorldPosition)||!Rotation(m.hmdWorldRotation)||!Rotation(m.networkWorldRotation))return Reject("invalid_metadata_pose_time");
            if(m.tracking!="tracked"&&m.tracking!="limited"&&m.tracking!="lost"&&m.tracking!="unknown")return Reject("invalid_metadata_tracking");
            string json=JsonUtility.ToJson(m);
            if(m.sequence==sequence){if(m.sampleTime!=time||json!=lastJson)return Reject("metadata_sample_mutated");Reason="duplicate";return false;}
            if(m.sequence<sequence)return Reject("metadata_sequence_regression");
            if(sequence>=0&&m.sampleTime<=time)return Reject("metadata_time_not_advancing");
            sequence=m.sequence;time=m.sampleTime;lastJson=json;Reason="ok";return true;
        }
        private bool Reject(string r){Reason=r;return false;}
        public static bool Finite(double v)=>!double.IsNaN(v)&&!double.IsInfinity(v);
        public static bool Finite(Vector3 v)=>Finite(v.x)&&Finite(v.y)&&Finite(v.z);
        public static bool Rotation(Quaternion q)=>Finite(q.x)&&Finite(q.y)&&Finite(q.z)&&Finite(q.w)&&Math.Abs((double)q.x*q.x+(double)q.y*q.y+(double)q.z*q.z+(double)q.w*q.w-1)<.002;
    }
    public sealed class MeasurementClockGuard
    {
        private double last=double.NaN,lastAdvance;
        public bool EpochRequired {get;private set;}
        public string Reason {get;private set;}="clock_unavailable";
        public bool Observe(double shared,double monotonic,double maxSilence)
        {
            if(EpochRequired)return false;
            if(!MetadataSequenceGate.Finite(shared)){Reason="clock_unavailable";return false;}
            if(MetadataSequenceGate.Finite(last)&&shared<last){EpochRequired=true;Reason="clock_regression_or_wrap_new_epoch_required";return false;}
            if(!MetadataSequenceGate.Finite(last)||shared>last){last=shared;lastAdvance=monotonic;}
            if(monotonic-lastAdvance>maxSilence){EpochRequired=true;Reason="clock_stopped_new_epoch_required";return false;}
            Reason="ok";return true;
        }
    }
}
