using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using RosMessageTypes.Std;
using Unity.Robotics.ROSTCPConnector;
using UnityEngine;

namespace ShareMr.Measurement
{
    public enum Observer { A, B }
    public enum ReferenceKind { LocalHmd, ReceivedUser1Hmd }
    public struct BottleSample
    {
        public string SessionId,SourceId,BottleId,ReferenceId,ClockId;
        public long Sequence;
        public double SampleTime;
        public ReferenceKind ReferenceKind;
        public string Tracking;
        public Vector3 HmdWorldPosition,NetworkWorldPosition;
        public Quaternion HmdWorldRotation;
    }

    // Only measurement execution order changes: existing bottle LateUpdate remains at its original order.
    [DefaultExecutionOrder(32000),DisallowMultipleComponent]
    public sealed class BottleMeasurementPublisher:MonoBehaviour
    {
        public bool measurementEnabled=false;
        public ROSConnection existingConnection;
        public Observer observer;
        public string sessionId="",sourceId="",bottleId="",referenceId="",clockId="";
        public Transform renderedBottle;
        public float maxAgeSeconds=.5f;
        public Func<double> SharedNetworkTime;
        public string Status { get; private set; }="OFF";
        public long UpdatesTotal=>receivedTotal;
        public long RegistrationCount {get;private set;}
        public long PublishCount {get;private set;}
        private string instanceId,registeredTopic,inputError="no_sample",configurationFingerprint;
        private ROSConnection registeredConnection;
        private BottleSample sample;
        private bool hasSample,wasEnabled;
        private long publishSequence,receivedTotal,lastSentTotal;
        private double nextPublish,previousPublish=double.NaN,lastReceive=double.NaN,receiveInterval=double.NaN;
        private static double Realtime=>(double)System.Diagnostics.Stopwatch.GetTimestamp()/System.Diagnostics.Stopwatch.Frequency;
        private static bool Finite(double v)=>!double.IsNaN(v)&&!double.IsInfinity(v);
        private static bool Finite(Vector3 v)=>Finite(v.x)&&Finite(v.y)&&Finite(v.z);
        private static bool Nonempty(string s)=>!string.IsNullOrWhiteSpace(s);
        private string Fingerprint()=>string.Join("\u001f",new[]{sessionId,sourceId,bottleId,referenceId,clockId,observer.ToString()});
        private void Awake(){instanceId=Guid.NewGuid().ToString("N");}
        private bool EnableEdge()
        {
            if(!measurementEnabled){if(wasEnabled)Invalidate("measurement_off");wasEnabled=false;return false;}
            if(!wasEnabled){wasEnabled=true;if(string.IsNullOrEmpty(instanceId))instanceId=Guid.NewGuid().ToString("N");inputError="new_sample_required";lastReceive=double.NaN;nextPublish=0;}
            return true;
        }
        public bool SubmitSourceSample(BottleSample incoming)
        {
            if(!EnableEdge())return false;
            if(configurationFingerprint!=null&&configurationFingerprint!=Fingerprint())return Invalidate("configuration_changed_new_epoch_required");
            if(incoming.SessionId!=sessionId||incoming.SourceId!=sourceId||incoming.BottleId!=bottleId||incoming.ReferenceId!=referenceId||incoming.ClockId!=clockId)return Invalidate("input_id_mismatch");
            if(incoming.ReferenceKind!=(observer==Observer.A?ReferenceKind.LocalHmd:ReferenceKind.ReceivedUser1Hmd))return Invalidate("wrong_hmd_reference");
            if(incoming.Sequence<0||!Finite(incoming.SampleTime)||!Finite(incoming.HmdWorldPosition)||!Finite(incoming.NetworkWorldPosition))return Invalidate("invalid_source_pose_or_time");
            var q=incoming.HmdWorldRotation;double norm=q.x*q.x+q.y*q.y+q.z*q.z+q.w*q.w;
            if(!Finite(norm)||Math.Abs(norm-1)>.002)return Invalidate("invalid_hmd_rotation");
            if(incoming.Tracking!="tracked"&&incoming.Tracking!="limited"&&incoming.Tracking!="lost"&&incoming.Tracking!="unknown")return Invalidate("invalid_tracking");
            if(hasSample&&incoming.Sequence<=sample.Sequence){
                if(incoming.Sequence==sample.Sequence&&incoming.SampleTime==sample.SampleTime){
                    if(!incoming.HmdWorldPosition.Equals(sample.HmdWorldPosition)||!incoming.NetworkWorldPosition.Equals(sample.NetworkWorldPosition)||!incoming.HmdWorldRotation.Equals(sample.HmdWorldRotation)||incoming.Tracking!=sample.Tracking)return Invalidate("source_sample_mutated");
                    return false;
                }
                return Invalidate("source_sequence_regression");
            }
            if(hasSample&&incoming.SampleTime<=sample.SampleTime)return Invalidate("source_time_not_advancing");
            double now=Realtime;receiveInterval=Finite(lastReceive)?now-lastReceive:double.NaN;lastReceive=now;
            sample=incoming;hasSample=true;receivedTotal++;inputError="";if(configurationFingerprint==null)configurationFingerprint=Fingerprint();return true;
        }
        public bool Invalidate(string reason){inputError=Nonempty(reason)?reason:"invalidated";Status="N/A:"+inputError;return false;}
        // Epoch changes are explicit and require a new recorder directory. Never reset a guard inside an active epoch.
        public void ResetForNewEpoch(string newSession,string newClock)
        {
            if(measurementEnabled)throw new InvalidOperationException("Disable measurement before epoch reset");
            if(!Nonempty(newSession)||!Nonempty(newClock)||newSession==sessionId||newClock==clockId)throw new ArgumentException("New session and clock IDs required");
            sessionId=newSession;clockId=newClock;instanceId=Guid.NewGuid().ToString("N");hasSample=false;wasEnabled=false;configurationFingerprint=null;
            publishSequence=receivedTotal=lastSentTotal=0;previousPublish=lastReceive=receiveInterval=double.NaN;inputError="new_epoch_no_sample";
        }
        private void LateUpdate()
        {
            if(!EnableEdge())return;
            if(!existingConnection||!Nonempty(sessionId)||!Nonempty(sourceId)||!Nonempty(bottleId)||!Nonempty(referenceId)||!Nonempty(clockId)){Status="N/A:explicit_bindings_required";return;}
            if(configurationFingerprint!=null&&configurationFingerprint!=Fingerprint()){Invalidate("configuration_changed_new_epoch_required");return;}
            string topic="/share_mr/measurement/quest_"+(observer==Observer.A?"a":"b");
            if(registeredTopic!=null&&registeredTopic!=topic){Invalidate("observer_changed_restart_required");return;}
            if(registeredConnection!=null&&registeredConnection!=existingConnection){Invalidate("connection_changed_restart_required");return;}
            if(!existingConnection.HasConnectionThread||existingConnection.HasConnectionError){Status="N/A:connection_unavailable";return;}
            if(registeredTopic==null){
                if(existingConnection.GetTopic(topic)!=null){Invalidate("measurement_topic_already_owned");return;}
                try { existingConnection.RegisterPublisher(topic,"std_msgs/String",1,false); }
                catch(Exception error){Invalidate("registration_error:"+error.GetType().Name);return;}
                registeredTopic=topic;registeredConnection=existingConnection;configurationFingerprint=Fingerprint();RegistrationCount++;
                nextPublish=Realtime+.5;return;
            }
            double monotonic=Realtime;if(monotonic<nextPublish)return;nextPublish=monotonic+.1;
            try{existingConnection.Publish(topic,new StringMsg(CreateJson(monotonic)));PublishCount++;}
            catch(Exception error){Invalidate("publish_error:"+error.GetType().Name);}
        }
        public string CreateJsonForVerification(double monotonic){if(!EnableEdge())return null;return CreateJson(monotonic);}
        private string CreateJson(double monotonic)
        {
            double now=double.NaN;try{if(SharedNetworkTime!=null)now=SharedNetworkTime();}catch(Exception){ }
            double age=hasSample&&Finite(now)?now-sample.SampleTime:double.NaN;
            double silence=hasSample&&Finite(lastReceive)?monotonic-lastReceive:double.NaN;
            string reason=inputError;
            if(!hasSample)reason="no_sample";else if(!Finite(now))reason="clock_unavailable";
            else if(!Finite(maxAgeSeconds)||maxAgeSeconds<=0)reason="invalid_age_limit";
            else if(!Finite(age)||age<0)reason="clock_discontinuity";
            else if(!Finite(silence)||age>maxAgeSeconds||silence>maxAgeSeconds)reason="stale_source";
            else if(sample.Tracking!="tracked")reason="tracking_"+sample.Tracking;
            bool valid=hasSample&&string.IsNullOrEmpty(reason);
            bool renderValid=valid&&renderedBottle&&renderedBottle.gameObject.activeInHierarchy&&Finite(renderedBottle.position);
            var data=new Dictionary<string,object>{
                {"schema_version",1},{"observer_id",observer.ToString()},{"publisher_instance_id",instanceId},{"session_id",sessionId},{"source_id",sourceId},{"bottle_id",bottleId},{"reference_id",referenceId},{"clock_id",clockId},
                {"frame","unity_hmd_ruf_m"},{"reference_kind",observer==Observer.A?"local_hmd":"received_user1_hmd"},{"publish_sequence",publishSequence++},
                {"source_sequence",hasSample?(object)sample.Sequence:null},{"received_updates_total",receivedTotal},{"new_source_sequences",receivedTotal-lastSentTotal},
                {"observe_time_s",now},{"sample_time_s",hasSample?(object)sample.SampleTime:null},{"data_age_s",age},{"receive_silence_s",silence},{"receive_interval_s",receiveInterval},
                {"publish_interval_s",monotonic-previousPublish},{"publish_utc",DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)},{"tracking",hasSample?sample.Tracking:"unknown"},
                {"network_valid",valid},{"render_valid",renderValid},{"reason",!valid?reason:(renderValid?"":"render_transform_unavailable")}};
            if(valid){AddVector(data,"hmd_world",sample.HmdWorldPosition);var q=sample.HmdWorldRotation.normalized;
                data["hmd_qx"]=q.x;data["hmd_qy"]=q.y;data["hmd_qz"]=q.z;data["hmd_qw"]=q.w;
                AddMeasurement(data,"network",sample.NetworkWorldPosition,q);if(renderValid)AddMeasurement(data,"render",renderedBottle.position,q);}
            previousPublish=monotonic;lastSentTotal=receivedTotal;Status=valid?"sample_ready":"N/A:"+reason;return ToJson(data);
        }
        private void AddMeasurement(Dictionary<string,object> data,string prefix,Vector3 world,Quaternion q)
        {
            Vector3 rel=Quaternion.Inverse(q)*(world-sample.HmdWorldPosition);AddVector(data,prefix+"_world",world);AddVector(data,prefix,rel);data[prefix+"_distance_m"]=rel.magnitude;
        }
        private static void AddVector(Dictionary<string,object> data,string prefix,Vector3 p){data[prefix+"_x_m"]=p.x;data[prefix+"_y_m"]=p.y;data[prefix+"_z_m"]=p.z;}
        private static string Quote(string value)
        {
            if(value==null)return "null";var b=new StringBuilder("\"");foreach(char c in value){if(c=='"'||c=='\\')b.Append('\\').Append(c);else if(c<32)b.Append("\\u").Append(((int)c).ToString("x4"));else b.Append(c);}return b.Append('"').ToString();
        }
        private static string ToJson(Dictionary<string,object> data)
        {
            var b=new StringBuilder("{");bool first=true;foreach(var pair in data){if(!first)b.Append(',');first=false;b.Append(Quote(pair.Key)).Append(':');var value=pair.Value;
                if(value==null)b.Append("null");else if(value is string)b.Append(Quote((string)value));else if(value is bool)b.Append((bool)value?"true":"false");
                else if(value is float||value is double){double n=Convert.ToDouble(value,CultureInfo.InvariantCulture);b.Append(Finite(n)?n.ToString("R",CultureInfo.InvariantCulture):"null");}
                else b.Append(Convert.ToString(value,CultureInfo.InvariantCulture));}return b.Append('}').ToString();
        }
        private void OnDisable(){Invalidate("component_disabled");wasEnabled=false;}
    }
}
