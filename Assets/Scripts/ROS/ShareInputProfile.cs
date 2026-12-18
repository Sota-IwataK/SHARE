using System;
using System.Text.RegularExpressions;

/// <summary>External per-device settings for the common APK. Names are user-confirmed labels.</summary>
[Serializable]
public sealed class ShareInputProfile
{
    public const string QuestARosIp = "192.168.11.47";
    public const string QuestBRosIp = "192.168.11.18";

    public int schemaVersion = 1;
    public string testId, stage = "T0", quest, serial, participant, metaUsername, rosIp;
    public int rosPort = 10000;
    public string mode = "Shared", room;
    public bool autoJoin = true, armInputs, startPalm, worldLock, showHud = true;

    public SharedMRParticipantId Participant => participant == "User1" ? SharedMRParticipantId.User1
        : participant == "User2" ? SharedMRParticipantId.User2 : SharedMRParticipantId.Unassigned;

    public bool Validate(out string reason)
    {
        reason = string.Empty;
        if (schemaVersion != 1) reason = "Unsupported input profile version.";
        else if (string.IsNullOrEmpty(testId) || !Regex.IsMatch(testId, "^[A-Za-z0-9_-]{1,48}$"))
            reason = "A valid test ID is required.";
        else if (string.IsNullOrEmpty(stage) || !Regex.IsMatch(stage, "^T[0-6][A-Za-z0-9_-]*$"))
            reason = "Stage must be T0 through T6.";
        else if (mode != "Solo" && mode != "Shared") reason = "Mode must be Solo or Shared.";
        else if (string.IsNullOrWhiteSpace(room) || room.Length > 64) reason = "A room name of at most 64 characters is required.";
        else if (rosPort != 10000) reason = "The approved ROS port is 10000.";
        else if (quest == "A")
        {
            if (serial != "340YC10G7L02HH" || participant != "User1" || rosIp != QuestARosIp
                || metaUsername != "seki.lab") reason = "Quest A requires L02HH / User1 / seki.lab / " + QuestARosIp + ".";
        }
        else if (quest == "B")
        {
            if (serial != "340YC10H0807SR" || participant != "User2" || rosIp != QuestBRosIp
                || metaUsername != "Sir0_y_k") reason = "Quest B requires 807SR / User2 / Sir0_y_k / " + QuestBRosIp + ".";
        }
        else reason = "Quest must be A or B.";
        return reason.Length == 0;
    }

    public bool SameIdentityAndEndpoint(ShareInputProfile other) => other != null
        && quest == other.quest && serial == other.serial && participant == other.participant
        && metaUsername == other.metaUsername && rosIp == other.rosIp && rosPort == other.rosPort
        && testId == other.testId;

    public PhotonSharedMRSessionSettings SessionSettings() => new PhotonSharedMRSessionSettings {
        participantId = Participant, deviceType = ShareDeviceType.QuestStandalone,
        role = SharedUserRole.ManipulatorOperator, robotTarget = SharedMRRobotTarget.Amir,
        userName = metaUsername, roomName = room, isHostLikeUser = quest == "A"
    };
}
