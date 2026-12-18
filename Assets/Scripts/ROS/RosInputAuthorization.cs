using System;

/// <summary>Local operator authorization. Remote readiness is not a prerequisite.</summary>
public readonly struct RosInputAuthorization
{
    public readonly bool HasLocalAvatar, LocalReady, RunnerRunning, HasLocalAuthority, Duplicate;
    public readonly SharedMRParticipantId Participant;
    public readonly SharedMRRobotTarget Target;
    public readonly SharedUserRole Role;

    public RosInputAuthorization(bool hasLocalAvatar, bool localReady, bool runnerRunning,
        bool hasLocalAuthority, SharedMRParticipantId participant, SharedMRRobotTarget target,
        SharedUserRole role, bool duplicate)
    {
        HasLocalAvatar = hasLocalAvatar; LocalReady = localReady; RunnerRunning = runnerRunning;
        HasLocalAuthority = hasLocalAuthority; Participant = participant; Target = target;
        Role = role; Duplicate = duplicate;
    }

    public bool CanPublish(bool controlInput, out string reason)
    {
        reason = string.Empty;
        if (!HasLocalAvatar) reason = "Waiting for the local Photon avatar.";
        else if (!RunnerRunning) reason = "Waiting for the local Photon connection.";
        else if (!LocalReady) reason = "Waiting for local Photon metadata.";
        else if (!HasLocalAuthority) reason = "The local avatar has no input authority.";
        else if (!PhotonSharedMRSessionSettings.TryGetRosUserId(Participant, out _))
            reason = "The local Participant ID is unassigned or invalid.";
        else if (Duplicate) reason = "The Participant ID is owned by another Photon player.";
        else if (!Enum.IsDefined(typeof(SharedMRRobotTarget), Target)
            || !Enum.IsDefined(typeof(SharedUserRole), Role)) reason = "Invalid local role or RobotTarget.";
        else if (controlInput && (Target == SharedMRRobotTarget.Observer || Role == SharedUserRole.Supervisor))
            reason = "The local role or RobotTarget has no control authority.";
        return reason.Length == 0;
    }

    public static bool RejectDuplicate(SharedMRParticipantId localId, int localOwner,
        SharedMRParticipantId otherId, int otherOwner, bool otherReady, bool sameRunner, bool otherActive)
    {
        if (!otherReady || !sameRunner || !otherActive || localId == SharedMRParticipantId.Unassigned
            || otherId != localId || otherOwner == localOwner) return false;
        // Keep the existing earlier-player rule; an unknown conflicting owner fails closed.
        return localOwner < 0 || otherOwner < 0 || otherOwner < localOwner;
    }
}
