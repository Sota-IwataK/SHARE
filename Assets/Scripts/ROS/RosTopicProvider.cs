using System;
using System.Collections.Generic;
using UnityEngine;

#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

public enum RosInputTopicKey
{
    PalmPose,
    PalmPoseWorld,
    PalmPoseControlCenterWorld,
    PalmPoseHmdRelative,
    RightHandMecanumInput,
    GripperCommand,
    RobotTarget
}

public static class RosTopicProvider
{
    public const string PalmPose = "/palm_pose";
    public const string PalmPoseWorld = "/palm_pose_world";
    public const string PalmPoseControlCenterWorld = "/palm_pose_control_center_world";
    public const string PalmPoseHmdRelative = "/palm_pose_hmd_relative";
    public const string RightHandMecanumInput = "/amir/right_hand_mecanum_input";
    public const string GripperCommand = "/amir/gripper_cmd";
    public const string LegacyGraspCommand = "/grasp_command";
    public const string RobotTarget = "/robot_target";

    private const string SharedUserRoot = "/share/users/";
    private const float DuplicateScanIntervalSec = 0.25f;

    private static float nextDuplicateScanTime;
    private static string lastDuplicateKey;
    private static bool duplicateInUse;
    private static string duplicateReason;
    private static readonly Dictionary<RosInputTopicKey,string> loggedStates = new Dictionary<RosInputTopicKey,string>();
    private static readonly Dictionary<RosInputTopicKey,string> rejectedStates = new Dictionary<RosInputTopicKey,string>();
    private static PhotonSharedMRLoginPanel cachedLoginPanel;
    private static bool sharedModeSelected;
    public static int RoutingRevision { get; private set; }
    public static bool SharedModeSelected => IsSharedModeExpected();
    public static event Action<string> RoutingInvalidated;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetRuntime()
    {
        sharedModeSelected = false;
        RoutingRevision = 0;
        RoutingInvalidated = null;
        nextDuplicateScanTime = 0f;
        lastDuplicateKey = string.Empty;
        loggedStates.Clear(); rejectedStates.Clear();
        duplicateInUse = false;
        duplicateReason = string.Empty;
        cachedLoginPanel = null;
    }

    public static void SelectSharedMode()
    {
        if (sharedModeSelected) return;
        sharedModeSelected = true;
        ReleaseLocalState("Shared selected");
    }

    /// <summary>Call after explicitly selecting Solo, with the Photon runner stopped.</summary>
    public static void SelectSoloMode()
    {
        sharedModeSelected = false;
        ReleaseLocalState("Solo selected");
    }

    public static bool TryResolveTopic(RosInputTopicKey key, string legacyTopic, out string topic, out string reason)
    {
        topic = NormalizeTopic(legacyTopic, GetDefaultLegacyTopic(key));
        reason = string.Empty;

        if (!IsSharedModeExpected())
        {
            return true;
        }

        // Never return a legacy topic from a failed Shared resolution.
        topic = string.Empty;

        if (!TryGetLocalRosUserId(out string rosUserId, out reason))
        {
            LogRejectedOnce(key, reason);
            return false;
        }

        if (IsDuplicateLocalParticipant(out reason))
        {
            LogRejectedOnce(key, reason);
            ReportUserSessionIssue(reason);
            return false;
        }

        if (!ValidateLocalAuthorization(key, out reason))
        {
            LogRejectedOnce(key, reason);
            return false;
        }

        topic = BuildSharedTopic(rosUserId, key);
        LogStateOnce(rosUserId, key, topic);
        return true;
    }

    public static bool CanPublish(RosInputTopicKey key, out string reason)
    {
        reason = string.Empty;
        if (!IsSharedModeExpected())
        {
            return true;
        }

        if (!TryGetLocalRosUserId(out _, out reason))
        {
            LogRejectedOnce(key, reason);
            return false;
        }

        if (IsDuplicateLocalParticipant(out reason))
        {
            LogRejectedOnce(key, reason);
            ReportUserSessionIssue(reason);
            return false;
        }

        if (!ValidateLocalAuthorization(key, out reason))
        {
            LogRejectedOnce(key, reason);
            return false;
        }

        return true;
    }

    public static string GetDefaultLegacyTopic(RosInputTopicKey key)
    {
        switch (key)
        {
            case RosInputTopicKey.PalmPose:
                return PalmPose;
            case RosInputTopicKey.PalmPoseWorld:
                return PalmPoseWorld;
            case RosInputTopicKey.PalmPoseControlCenterWorld:
                return PalmPoseControlCenterWorld;
            case RosInputTopicKey.PalmPoseHmdRelative:
                return PalmPoseHmdRelative;
            case RosInputTopicKey.RightHandMecanumInput:
                return RightHandMecanumInput;
            case RosInputTopicKey.GripperCommand:
                return GripperCommand;
            case RosInputTopicKey.RobotTarget:
                return RobotTarget;
            default:
                return PalmPose;
        }
    }

    public static string BuildSharedTopic(string rosUserId, RosInputTopicKey key)
    {
        return SharedUserRoot + rosUserId + "/" + GetSharedLeafName(key);
    }

    public static bool TryGetLocalRosUserId(out string rosUserId, out string reason)
    {
        rosUserId = string.Empty;
        reason = string.Empty;

        NetworkUserAvatar localAvatar = NetworkUserAvatar.Local;
        if (localAvatar == null)
        {
            reason = "Shared ROS input is waiting for the local Photon user.";
            return false;
        }

        if (!localAvatar.IsNetworkStateReady)
        {
            reason = "Shared ROS input is waiting for Photon user metadata.";
            return false;
        }

        if (!PhotonSharedMRSessionSettings.TryGetRosUserId(localAvatar.ParticipantId, out rosUserId))
        {
            reason = "Shared ROS input rejected because ParticipantId is unassigned.";
            return false;
        }

        return true;
    }

    public static bool TryGetLocalRobotTargetValue(out string value, out string reason)
    {
        value = string.Empty;
        reason = string.Empty;

        NetworkUserAvatar localAvatar = NetworkUserAvatar.Local;
        if (localAvatar == null)
        {
            reason = "Shared ROS robot_target is waiting for the local Photon user.";
            return false;
        }

        if (!localAvatar.IsNetworkStateReady)
        {
            reason = "Shared ROS robot_target is waiting for Photon user metadata.";
            return false;
        }

        value = ConvertRobotTargetToRosValue(localAvatar.RobotTarget);
        return true;
    }

    public static void ReleaseLocalState(string source)
    {
        duplicateInUse = false;
        duplicateReason = string.Empty;
        lastDuplicateKey = string.Empty;
        loggedStates.Clear(); rejectedStates.Clear();
        nextDuplicateScanTime = 0f;
        RoutingRevision++;
        RoutingInvalidated?.Invoke(source);
        Debug.Log("[RosTopicProvider] Released shared ROS input state. source=" + source);
    }

    private static bool IsSharedModeExpected()
    {
        if (sharedModeSelected) return true;
        PhotonFusionSharedRoomBootstrap bootstrap = UnityEngine.Object.FindObjectOfType<PhotonFusionSharedRoomBootstrap>(true);
        if (bootstrap != null)
        {
            return bootstrap.SharedModeSelected || bootstrap.autoJoinOnStart;
        }

        return false;
    }

    private static bool ValidateLocalAuthorization(RosInputTopicKey key, out string reason)
    {
        NetworkUserAvatar local = NetworkUserAvatar.Local;
        bool running = false;
        bool authority = false;
#if FUSION_WEAVER && FUSION2
        running = local != null && local.Object != null && local.Object.IsValid
            && local.Runner != null && local.Runner.IsRunning;
        authority = running && local.IsLocalUser;
#else
        running = authority = local != null;
#endif
        var context = new RosInputAuthorization(local != null, local != null && local.IsNetworkStateReady,
            running, authority, local != null ? local.ParticipantId : SharedMRParticipantId.Unassigned,
            local != null ? local.RobotTarget : SharedMRRobotTarget.Observer,
            local != null ? local.CurrentRole : SharedUserRole.Supervisor, false);
        return context.CanPublish(IsControlInputTopic(key), out reason);
    }

    private static bool IsDuplicateLocalParticipant(out string reason)
    {
        reason = string.Empty;
        NetworkUserAvatar localAvatar = NetworkUserAvatar.Local;
        if (localAvatar == null)
        {
            return false;
        }

        SharedMRParticipantId localParticipantId = localAvatar.ParticipantId;
        string localKey = GetLocalDuplicateKey(localParticipantId);
        if (Time.unscaledTime < nextDuplicateScanTime && string.Equals(localKey, lastDuplicateKey, StringComparison.Ordinal))
        {
            reason = duplicateReason;
            return duplicateInUse;
        }

        nextDuplicateScanTime = Time.unscaledTime + DuplicateScanIntervalSec;
        lastDuplicateKey = localKey;
        duplicateInUse = false;
        duplicateReason = string.Empty;

        if (localParticipantId == SharedMRParticipantId.Unassigned)
        {
            return false;
        }

        int localOwnerOrder = GetPlayerOrder(localAvatar);
        NetworkUserAvatar[] avatars = UnityEngine.Object.FindObjectsOfType<NetworkUserAvatar>(true);
        for (int i = 0; i < avatars.Length; i++)
        {
            NetworkUserAvatar avatar = avatars[i];
            if (avatar == null || avatar == localAvatar || !avatar.IsNetworkStateReady)
            {
                continue;
            }
#if FUSION_WEAVER && FUSION2
            if (avatar.Object == null || !avatar.Object.IsValid || avatar.Runner != localAvatar.Runner) continue;
#endif
            if (avatar.IsLocalUser) continue;

            if (avatar.ParticipantId != localParticipantId)
            {
                continue;
            }

            int otherOwnerOrder = GetPlayerOrder(avatar);
            bool sameRunner = true, active = true;
#if FUSION_WEAVER && FUSION2
            sameRunner = avatar.Runner == localAvatar.Runner && avatar.Object != null && avatar.Object.IsValid;
            active = false;
            if (sameRunner && localAvatar.Runner != null && localAvatar.Runner.IsRunning)
            {
                foreach (PlayerRef player in localAvatar.Runner.ActivePlayers)
                    if (player.PlayerId == otherOwnerOrder) { active = true; break; }
            }
#endif
            if (!RosInputAuthorization.RejectDuplicate(localParticipantId, localOwnerOrder,
                avatar.ParticipantId, otherOwnerOrder, avatar.IsNetworkStateReady, sameRunner, active)) continue;

            duplicateInUse = true;
            duplicateReason = "Shared ROS input rejected because "
                + PhotonSharedMRSessionSettings.BuildParticipantDisplayName(localParticipantId)
                + " is owned by another Photon player.";
            Debug.LogWarning("[RosTopicProvider] Duplicate ParticipantId detected."
                + " participantId=" + localParticipantId
                + " localUser=" + localAvatar.DisplayPlayerLabel
                + " localPlayerOrder=" + localOwnerOrder
                + " remoteUser=" + avatar.DisplayPlayerLabel);
            return true;
        }

        return false;
    }

    private static string GetLocalDuplicateKey(SharedMRParticipantId participantId)
    {
        NetworkUserAvatar localAvatar = NetworkUserAvatar.Local;
        return participantId + "|" + GetPlayerOrder(localAvatar);
    }

    private static string GetSharedLeafName(RosInputTopicKey key)
    {
        switch (key)
        {
            case RosInputTopicKey.PalmPose:
                return "palm_pose";
            case RosInputTopicKey.PalmPoseWorld:
                return "palm_pose_world";
            case RosInputTopicKey.PalmPoseControlCenterWorld:
                return "palm_pose_control_center_world";
            case RosInputTopicKey.PalmPoseHmdRelative:
                return "palm_pose_hmd_relative";
            case RosInputTopicKey.RightHandMecanumInput:
                return "right_hand_mecanum_input";
            case RosInputTopicKey.GripperCommand:
                return "gripper_cmd";
            case RosInputTopicKey.RobotTarget:
                return "robot_target";
            default:
                return key.ToString();
        }
    }

    private static bool IsControlInputTopic(RosInputTopicKey key)
    {
        return key != RosInputTopicKey.RobotTarget;
    }

    private static bool LocalAvatarCanControl(out string reason)
    {
        reason = string.Empty;
        NetworkUserAvatar localAvatar = NetworkUserAvatar.Local;
        if (localAvatar == null || !localAvatar.IsNetworkStateReady)
        {
            reason = "Shared ROS control input is waiting for local Photon metadata.";
            return false;
        }

        if (localAvatar.RobotTarget == SharedMRRobotTarget.Observer || localAvatar.CurrentRole == SharedUserRole.Supervisor)
        {
            reason = "Shared ROS control input rejected because the local role or RobotTarget has no control authority.";
            return false;
        }

        return true;
    }

    private static string ConvertRobotTargetToRosValue(SharedMRRobotTarget robotTarget)
    {
        switch (robotTarget)
        {
            case SharedMRRobotTarget.Amir:
                return "amir";
            case SharedMRRobotTarget.Rover:
                return "rover";
            case SharedMRRobotTarget.Drone:
                return "drone";
            case SharedMRRobotTarget.Observer:
                return "observer";
            default:
                return "observer";
        }
    }

#if FUSION_WEAVER && FUSION2
    private static NetworkUserAvatar FindAvatarForPlayer(NetworkUserAvatar[] avatars, PlayerRef player)
    {
        for (int i = 0; i < avatars.Length; i++)
        {
            NetworkUserAvatar avatar = avatars[i];
            if (avatar == null || avatar.Object == null)
            {
                continue;
            }

            if (avatar.Object.InputAuthority == player)
            {
                return avatar;
            }
        }

        return null;
    }
#endif

    private static int GetPlayerOrder(NetworkUserAvatar avatar)
    {
#if FUSION_WEAVER && FUSION2
        if (avatar != null && avatar.Object != null && avatar.Object.IsValid)
        {
            return avatar.Object.InputAuthority.PlayerId;
        }
#endif
        return -1;
    }

    private static string NormalizeTopic(string topic, string fallback)
    {
        string normalized = string.IsNullOrWhiteSpace(topic) ? fallback : topic.Trim();
        return normalized.StartsWith("/") ? normalized : "/" + normalized;
    }

    private static void LogStateOnce(string rosUserId, RosInputTopicKey key, string topic)
    {
        string stateKey = rosUserId + "|" + key + "|" + topic;
        if (loggedStates.TryGetValue(key,out string previous) && stateKey == previous)
        {
            return;
        }

        loggedStates[key] = stateKey;
        rejectedStates.Remove(key);
        NetworkUserAvatar localAvatar = NetworkUserAvatar.Local;
        Debug.Log("[RosTopicProvider] Shared ROS input resolved."
            + " selectedUser=" + (localAvatar != null ? localAvatar.DisplayPlayerLabel : "None")
            + " rosUserId=" + rosUserId
            + " mode=Shared"
            + " key=" + key
            + " topic=" + topic);
    }

    private static void LogRejectedOnce(RosInputTopicKey key, string reason)
    {
        string rejectKey = key + "|" + reason;
        if (rejectedStates.TryGetValue(key,out string previous) && rejectKey == previous)
        {
            return;
        }

        rejectedStates[key] = rejectKey;
        Debug.LogWarning("[RosTopicProvider] Publish rejected."
            + " mode=Shared"
            + " key=" + key
            + " reason=" + reason);
    }

    private static void ReportUserSessionIssue(string reason)
    {
        if (cachedLoginPanel == null)
        {
            cachedLoginPanel = UnityEngine.Object.FindObjectOfType<PhotonSharedMRLoginPanel>(true);
        }

        if (cachedLoginPanel != null)
        {
            cachedLoginPanel.ShowExternalSessionError(reason);
        }
    }
}
