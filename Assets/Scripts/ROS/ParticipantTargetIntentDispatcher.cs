public interface IParticipantTargetIntentSink
{
    /// <summary>Returns true only when the transport accepted this complete message.</summary>
    bool TryEmit(string topic, ParticipantTargetIntentData intent, out string reason);
}

/// <summary>Offline orchestration of exact-object selection, build, and emission.</summary>
public sealed class ParticipantTargetIntentDispatcher
{
    private readonly SharedMRParticipantId participant;
    private readonly string writer;
    private readonly ParticipantTargetIntentSession session;
    private readonly IParticipantTargetIntentSink sink;

    public ParticipantTargetIntentSession Session => session;

    public ParticipantTargetIntentDispatcher(
        SharedMRParticipantId participant, string writer,
        ParticipantTargetIntentSession session, IParticipantTargetIntentSink sink)
    {
        this.participant = participant;
        this.writer = writer;
        this.session = session;
        this.sink = sink;
    }

    public bool TrySelect(
        NetworkedSharedSceneObject selectedBottle,
        out ParticipantTargetIntentData attempted,
        out string reason)
    {
        attempted = default;
        if (!ParticipantTargetIdentityResolver.TryResolve(
            selectedBottle, out CanonicalBottleIdentity identity, out reason))
        {
            return false;
        }
        return TryEmit(true, identity, out attempted, out reason);
    }

    public bool TryClear(
        out ParticipantTargetIntentData attempted, out string reason)
    {
        return TryEmit(false, null, out attempted, out reason);
    }

    private bool TryEmit(
        bool selected, CanonicalBottleIdentity? identity,
        out ParticipantTargetIntentData attempted, out string reason)
    {
        attempted = default;
        if (session == null || sink == null)
        {
            reason = "PublisherNotConfigured";
            return false;
        }
        if (!ParticipantTargetIntentBuilder.TryResolveTopic(
            participant, out string topic, out reason))
        {
            return false;
        }
        if (!session.TryGetNext(out ulong sequence, out ulong timestampNs))
        {
            reason = "InputClockOrSequenceUnavailable";
            return false;
        }
        if (!ParticipantTargetIntentBuilder.TryBuild(
            participant, writer, session.InputSession, sequence,
            session.ClockDomain, timestampNs, selected, identity,
            out ParticipantTargetIntentData intent, out reason))
        {
            return false;
        }
        attempted = intent;
        if (!sink.TryEmit(topic, intent, out reason))
        {
            return false;
        }
        session.RecordEmitted(sequence, timestampNs);
        reason = "Emitted";
        return true;
    }
}
