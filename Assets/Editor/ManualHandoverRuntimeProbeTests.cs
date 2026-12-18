using NUnit.Framework;

public sealed class ManualHandoverRuntimeProbeTests
{
    [Test]
    public void DevelopmentGateRequiresDebugBuildAndExplicitFlag()
    {
        Assert.IsFalse(ManualHandoverRuntimeProbe.IsDevelopmentProbeEnabled(
            false, new[] { ManualHandoverRuntimeProbe.EnableArgument }));
        Assert.IsFalse(ManualHandoverRuntimeProbe.IsDevelopmentProbeEnabled(
            true, new[] { "-unrelated" }));
        Assert.IsTrue(ManualHandoverRuntimeProbe.IsDevelopmentProbeEnabled(
            true, new[] { ManualHandoverRuntimeProbe.EnableArgument }));
    }

    [TestCase("User1", SharedMRParticipantId.User1)]
    [TestCase("user2", SharedMRParticipantId.User2)]
    [TestCase("3", SharedMRParticipantId.User3)]
    public void ParticipantOverrideParsesAssignedParticipants(
        string raw,
        SharedMRParticipantId expected)
    {
        Assert.IsTrue(ManualHandoverRuntimeProbe.TryParseParticipant(raw, out var actual));
        Assert.AreEqual(expected, actual);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("Unassigned")]
    [TestCase("User4")]
    public void ParticipantOverrideRejectsMissingOrUnassignedValues(string raw)
    {
        Assert.IsFalse(ManualHandoverRuntimeProbe.TryParseParticipant(raw, out var actual));
        Assert.AreEqual(SharedMRParticipantId.Unassigned, actual);
    }

    [TestCase("init-a|trial_01", ManualHandoverProbeCommand.InitializeCaseA, "trial_01")]
    [TestCase("request-duplicate", ManualHandoverProbeCommand.DuplicateRequest, "fallback")]
    [TestCase("ready_wrong_object", ManualHandoverProbeCommand.WrongObjectReady, "fallback")]
    [TestCase("request-wrong-claim", ManualHandoverProbeCommand.WrongClaimedParticipantRequest, "fallback")]
    [TestCase("retire", ManualHandoverProbeCommand.Retire, "fallback")]
    [TestCase("dump-lifecycle", ManualHandoverProbeCommand.DumpLifecycle, "fallback")]
    [TestCase("new-session-b|trial_02", ManualHandoverProbeCommand.InitializeNextCaseB, "trial_02")]
    [TestCase("request-retired", ManualHandoverProbeCommand.SubmitRetiredRequest, "fallback")]
    [TestCase("ready-retired", ManualHandoverProbeCommand.SubmitRetiredReady, "fallback")]
    [TestCase("capacity-boundary|capacity_01", ManualHandoverProbeCommand.RunCapacityBoundary, "capacity_01")]
    public void CommandParserProducesExplicitCommand(
        string raw,
        ManualHandoverProbeCommand expected,
        string expectedToken)
    {
        Assert.IsTrue(ManualHandoverRuntimeProbe.TryParseCommand(
            raw, "fallback", out ManualHandoverProbeCommandEnvelope envelope));
        Assert.AreEqual(expected, envelope.Command);
        Assert.AreEqual(expectedToken, envelope.RunToken);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("unknown-command")]
    public void CommandParserRejectsUnknownOrEmptyCommand(string raw)
    {
        Assert.IsFalse(ManualHandoverRuntimeProbe.TryParseCommand(
            raw, "fallback", out _));
    }

    [TestCase(ManualHandoverProbeCase.CaseA,
        SharedMRParticipantId.User1, SharedMRParticipantId.User2, 101, 202, 103020201UL)]
    [TestCase(ManualHandoverProbeCase.CaseB,
        SharedMRParticipantId.User2, SharedMRParticipantId.User1, 202, 101, 103020202UL)]
    public void VerificationSessionUsesFrozenRolesAndFullCanonicalIdentity(
        ManualHandoverProbeCase probeCase,
        SharedMRParticipantId giver,
        SharedMRParticipantId receiver,
        int giverRobot,
        int receiverRobot,
        ulong objectId)
    {
        Assert.IsTrue(ManualHandoverRuntimeProbe.TryCreateVerificationSession(
            probeCase, "trial-01", 1234UL, out ManualHandoverSession session));
        Assert.AreEqual(giver, session.RoleBinding.GiverParticipantId);
        Assert.AreEqual(receiver, session.RoleBinding.ReceiverParticipantId);
        Assert.AreEqual(giverRobot, session.RoleBinding.GiverRobotId);
        Assert.AreEqual(receiverRobot, session.RoleBinding.ReceiverRobotId);
        Assert.AreEqual("p103a-runtime-probe", session.TargetBottleKey.SourceId);
        StringAssert.Contains("trial-01", session.TargetBottleKey.SessionId);
        Assert.AreEqual(objectId, session.TargetBottleKey.ObjectId);
        Assert.AreEqual(ManualHandoverRuntimeProbe.CreatedSequence, session.CreatedSequence);
    }
}
