using System;
using RosMessageTypes.Std;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;

/// <summary>Separate enqueue and completed stream-write observations; neither proves PC receipt.</summary>
public static class ShareInputMetrics
{
    [Serializable]
    public sealed class Sample
    {
        public string key, topic, type, sourceState, currentReason, lastRejectedReason;
        public bool publisherRegisteredLocally, tracking;
        public int registrationRequested, registrationEpoch;
        public long attempts, enqueued, streamWrites, rejected, openEnqueued, closeEnqueued,
            openWritten, closeWritten, activeWritten, stopWritten;
        public string lastEnqueuedUtc, lastWrittenUtc, lastCommand;
        public float[] last4 = new float[4];
    }
    sealed class Channel
    {
        public readonly object Sync = new object();
        public readonly Sample Data;
        public Channel(string key) { Data = new Sample { key = key }; }
    }
    static Channel[] channels = NewChannels();
    public static Func<string, int> AdditionalClassifier;
    static Channel[] NewChannels() => new[] { new Channel("PalmPose"), new Channel("Gripper"), new Channel("Mecanum") };
    public static void Reset() { channels = NewChannels(); }
    public static int Index(RosInputTopicKey key) => key == RosInputTopicKey.PalmPose ? 0
        : key == RosInputTopicKey.GripperCommand ? 1 : key == RosInputTopicKey.RightHandMecanumInput ? 2 : -1;
    public static int TopicIndex(string topic)
    {
        if (string.IsNullOrEmpty(topic)) return -1;
        int additional = AdditionalClassifier?.Invoke(topic) ?? -1;
        if (additional >= 0) return additional;
        if (topic == "/palm_pose" || topic.EndsWith("/palm_pose", StringComparison.Ordinal)) return 0;
        if (topic == "/grasp_command" || topic.EndsWith("/gripper_cmd", StringComparison.Ordinal)) return 1;
        if (topic.EndsWith("/right_hand_mecanum_input", StringComparison.Ordinal)) return 2;
        return -1;
    }
    static void Change(int index, Action<Sample> action)
    {
        if (index < 0) return;
        Channel channel = channels[index];
        lock (channel.Sync) action(channel.Data);
    }
    public static void Attempt(RosInputTopicKey key) => Change(Index(key), d => d.attempts++);
    public static void Reject(string topic, string reason) => Change(TopicIndex(topic), d => {
        d.rejected++; d.lastRejectedReason = reason;
    });
    public static void Reject(RosInputTopicKey key, string reason) => Change(Index(key), d => {
        d.rejected++; d.lastRejectedReason = reason;
    });
    public static void State(RosInputTopicKey key, string state, bool tracking, string reason) => Change(Index(key), d => {
        d.sourceState = state; d.tracking = tracking; d.currentReason = reason;
    });
    public static void Binding(RosInputTopicKey key, string topic, string type, bool registered) => Change(Index(key), d => {
        d.topic = topic; d.type = type; d.publisherRegisteredLocally = registered;
    });
    public static void Registration(string topic, string type, int epoch) => Change(TopicIndex(topic), d => {
        d.registrationRequested++; d.registrationEpoch = epoch;
    });
    public static void Enqueued(string topic, Message message) => Change(TopicIndex(topic), d => {
        d.enqueued++; d.lastEnqueuedUtc = DateTimeOffset.UtcNow.ToString("o");
        if (message is StringMsg text) {
            d.lastCommand = text.data;
            if (text.data == "open") d.openEnqueued++; else if (text.data == "close") d.closeEnqueued++;
        }
    });
    public static void Written(string topic, Message message) => Change(TopicIndex(topic), d => {
        d.streamWrites++; d.lastWrittenUtc = DateTimeOffset.UtcNow.ToString("o");
        if (message is StringMsg text) {
            d.lastCommand = text.data;
            if (text.data == "open") d.openWritten++; else if (text.data == "close") d.closeWritten++;
        }
        if (message is Float32MultiArrayMsg array && array.data != null && array.data.Length == 4) {
            Array.Copy(array.data, d.last4, 4);
            if (array.data[0] == 0) d.stopWritten++; else d.activeWritten++;
        }
    });
    public static Sample[] Snapshot()
    {
        var output = new Sample[3];
        for (int i = 0; i < output.Length; i++) {
            var channel = channels[i];
            lock (channel.Sync) {
                // JSON is built on the Unity thread; copy values so the I/O thread cannot mutate the sample.
                var d = channel.Data;
                output[i] = new Sample { key=d.key, topic=d.topic, type=d.type, sourceState=d.sourceState,
                    currentReason=d.currentReason, lastRejectedReason=d.lastRejectedReason,
                    publisherRegisteredLocally=d.publisherRegisteredLocally, tracking=d.tracking,
                    registrationRequested=d.registrationRequested, registrationEpoch=d.registrationEpoch,
                    attempts=d.attempts, enqueued=d.enqueued, streamWrites=d.streamWrites, rejected=d.rejected,
                    openEnqueued=d.openEnqueued, closeEnqueued=d.closeEnqueued, openWritten=d.openWritten,
                    closeWritten=d.closeWritten, activeWritten=d.activeWritten, stopWritten=d.stopWritten,
                    lastEnqueuedUtc=d.lastEnqueuedUtc, lastWrittenUtc=d.lastWrittenUtc, lastCommand=d.lastCommand,
                    last4=(float[])d.last4.Clone() };
            }
        }
        return output;
    }
}
