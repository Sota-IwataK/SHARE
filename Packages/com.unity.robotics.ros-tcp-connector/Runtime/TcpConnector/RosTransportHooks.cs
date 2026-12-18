using System;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;

namespace Unity.Robotics.ROSTCPConnector
{
    /// <summary>Optional hooks. Wire callbacks run on the I/O thread and must not call Unity APIs.</summary>
    public static class RosTransportHooks
    {
        public static Action<ROSConnection> ConfigureBeforeConnect;
        public static Func<string, Message, bool> AllowEnqueue;
        public static Func<string, long> CaptureStamp;
        public static Func<string, Message, long, bool> AllowWire;
        public static Action<string, Message> Enqueued, Written;
        public static Action<string, string> Rejected;
        // A registration request, not a server acknowledgement.
        public static Action<string, string, int> PublisherRegistered;
        public static long Stamp(string topic) => CaptureStamp?.Invoke(topic) ?? 0;
        public static bool CanEnqueue(string topic, Message message)
        {
            if (AllowEnqueue == null || AllowEnqueue(topic, message)) return true;
            Rejected?.Invoke(topic, "enqueue_gate"); return false;
        }
        public static bool CanWrite(string topic, Message message, long stamp)
        {
            if (AllowWire == null || AllowWire(topic, message, stamp)) return true;
            Rejected?.Invoke(topic, "wire_gate_or_stale_epoch"); return false;
        }
        public static void Reset()
        {
            ConfigureBeforeConnect = null; AllowEnqueue = null; CaptureStamp = null; AllowWire = null;
            Enqueued = null; Written = null; Rejected = null; PublisherRegistered = null;
        }
    }
}
