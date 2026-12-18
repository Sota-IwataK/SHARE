using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Meta.XR.MRUtilityKit;
using UnityEngine;
using UnityEngine.XR;
#if FUSION_WEAVER && FUSION2
using Fusion;
#endif

/// <summary>Meta adapter. Never changes ROS calibration or uses Photon master as the physical host.</summary>
[DisallowMultipleComponent]
public sealed class WorldLockColocationController : MonoBehaviour
{
    public static WorldLockColocationController Instance { get; private set; }
    public PhotonFusionSharedRoomBootstrap bootstrap;
    public OVRCameraRig rig;
    public Transform activeHead;
    public MRUK mruk;
    [Tooltip("Explicit physical-host preference, independent of the Photon master.")]
    public SharedMRParticipantId preferredHostParticipant = SharedMRParticipantId.User1;
    public string Status { get; private set; } = "Solo";
    private OVRSpatialAnchor localAnchor;
    private OVRSpatialAnchor appliedAnchor;
    private bool localReady;
    private int generation;
    public int AlignmentGeneration => generation;
    private int observedEpoch = -1;
    private bool attemptStarted;
    private float nextHostRequest;
    private bool reportedReady;
    private bool wasShared;
    private int resetFrame;
#if FUSION_WEAVER && FUSION2
    private SharedColocationStateNetwork observedState;
    private NetworkRunner observedRunner;
#endif

    public bool SpatialOperationsReady
    {
        get
        {
            if (bootstrap == null) return false;
            if (!bootstrap.SharedModeSelected) return true;
#if FUSION_WEAVER && FUSION2
            var state = SharedColocationStateNetwork.Instance;
            return isActiveAndEnabled && bootstrap.IsRunning && state != null && state == observedState
                && state.Available && state.Epoch == observedEpoch && state.Published
                && state.IsActive(state.ColocationHost) && localReady && localAnchor != null && localAnchor.Localized
                && mruk != null && mruk.IsWorldLockActive && TrackingValid()
                && rig != null && rig.centerEyeAnchor != null && activeHead != null
                && Vector3.Distance(rig.centerEyeAnchor.position, activeHead.position) <= 0.03f;
#else
            return false;
#endif
        }
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            enabled = false;
            return;
        }
        Instance = this;
        ResetLocal("Solo");
    }

    private void OnDisable() { RevokeReadiness(); ResetLocal("Alignment paused"); }
    private void OnDestroy() { if (Instance == this) Instance = null; }
    private void OnApplicationFocus(bool focused)
    {
        if (!focused) { RevokeReadiness(); ResetLocal("Headset tracking paused"); }
    }
    private void OnApplicationPause(bool paused)
    {
        if (paused) { RevokeReadiness(); ResetLocal("Headset tracking paused"); }
    }

    private static bool TrackingValid()
    {
        return Application.isFocused && InputDevices.GetDeviceAtXRNode(XRNode.Head)
            .TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && tracked;
    }

    private void RevokeReadiness()
    {
#if FUSION_WEAVER && FUSION2
        if (observedState != null && observedState.Available) observedState.ReportReady(observedState.Epoch, false);
#endif
    }

    private void Update()
    {
#if FUSION_WEAVER && FUSION2
        bool shared = bootstrap != null && bootstrap.SharedModeSelected;
        var state = SharedColocationStateNetwork.Instance;
        if (!shared || !bootstrap.IsRunning || state == null || !state.Available)
        {
            if (wasShared || observedState != null) ResetLocal(shared ? "Waiting for room" : "Solo");
            observedState = null;
            observedRunner = null;
            observedEpoch = -1;
            wasShared = shared;
            return;
        }
        wasShared = true;
        if (state != observedState || state.Runner != observedRunner || state.Epoch != observedEpoch)
        {
            ResetLocal("Waiting for shared space");
            observedState = state;
            observedRunner = state.Runner;
            observedEpoch = state.Epoch;
        }
        // Let MRUK reset the old TrackingSpace before sampling a new physical anchor pose.
        if (Time.frameCount <= resetFrame) return;
        if (state.ColocationHost == PlayerRef.None)
        {
            if (NetworkUserAvatar.Local != null && NetworkUserAvatar.Local.IsNetworkStateReady
                && NetworkUserAvatar.Local.ParticipantId == preferredHostParticipant
                && Time.unscaledTime >= nextHostRequest)
            {
                nextHostRequest = Time.unscaledTime + 2f;
                state.RequestHost();
            }
            return;
        }
        if (!attemptStarted && (state.ColocationHost == state.Runner.LocalPlayer || state.Published))
        {
            attemptStarted = true;
            RunAlignment(state, generation, observedEpoch);
        }
        bool ready = SpatialOperationsReady;
        if (ready != reportedReady)
        {
            state.ReportReady(state.Epoch, ready);
            reportedReady = ready;
            if (ready) SetStatus("Shared space ready");
        }
#endif
    }

    /// <summary>May be wired to an explicit UI button if another participant should replace the preferred host.</summary>
    public void RequestHost()
    {
#if FUSION_WEAVER && FUSION2
        SharedColocationStateNetwork.Instance?.RequestHost();
#endif
    }

    public void RetryAlignment()
    {
#if FUSION_WEAVER && FUSION2
        var state = observedState;
        if (state == null || !state.Available) return;
        state.ReportReady(state.Epoch, false);
        if (state.ColocationHost == state.Runner.LocalPlayer) state.RestartHostEpoch();
        else ResetLocal("Retrying alignment");
#endif
    }

#if FUSION_WEAVER && FUSION2
    private bool Current(SharedColocationStateNetwork state, int capturedGeneration, int epoch, NetworkRunner capturedRunner)
    {
        return this != null && isActiveAndEnabled && state != null && state == observedState
            && bootstrap != null && bootstrap.SharedModeSelected && state.Available
            && state.Runner == capturedRunner && capturedRunner == bootstrap.Runner && state.IsActive(state.ColocationHost)
            && ColocationProtocol.MatchesAttempt(capturedGeneration, generation, epoch, state.Epoch, bootstrap.IsRunning);
    }

    private async void RunAlignment(SharedColocationStateNetwork state, int capturedGeneration, int epoch)
    {
        OVRSpatialAnchor candidate = null;
        NetworkRunner capturedRunner = state.Runner;
        try
        {
            if (rig == null || activeHead == null || mruk == null || !Application.isFocused)
                throw new InvalidOperationException("Rig, MRUK or headset focus is unavailable.");
            bool host = state.ColocationHost == state.Runner.LocalPlayer;
            if (host && !state.Published)
            {
                SetStatus("Creating shared space");
                var go = new GameObject("ColocationAnchor_" + epoch);
                go.transform.SetPositionAndRotation(activeHead.position + activeHead.forward,
                    Quaternion.Euler(0f, activeHead.eulerAngles.y, 0f));
                candidate = go.AddComponent<OVRSpatialAnchor>();
                if (!await candidate.WhenCreatedAsync() || !await candidate.WhenLocalizedAsync())
                    throw new InvalidOperationException("Anchor creation or localization failed.");
                if (!Current(state, capturedGeneration, epoch, capturedRunner)) return;
                Guid group = Guid.NewGuid();
                var shareResult = await candidate.ShareAsync(group);
                if (!Current(state, capturedGeneration, epoch, capturedRunner)) return;
                if (!shareResult.Success) throw new InvalidOperationException("Anchor sharing failed: " + shareResult.Status);
                // Capture before MRUK starts modifying TrackingSpace.
                Pose hostPose = new Pose(candidate.transform.position, candidate.transform.rotation);
                state.Publish(epoch, group, candidate.Uuid, hostPose);
                for (int i = 0; i < 150 && !state.Published; i++)
                {
                    await Task.Delay(100);
                    if (!Current(state, capturedGeneration, epoch, capturedRunner)) return;
                }
                if (!state.Published || state.AnchorUuid.ToString() != candidate.Uuid.ToString())
                    throw new InvalidOperationException("Room did not accept the anchor record.");
            }
            else
            {
                SetStatus("Locating shared space");
                if (!ColocationProtocol.IsValidPayload(epoch, state.GroupUuid.ToString(), state.AnchorUuid.ToString(),
                    state.HostPosition, state.HostRotation)) throw new InvalidOperationException("Invalid anchor record.");
                var unbound = new List<OVRSpatialAnchor.UnboundAnchor>();
                var result = await OVRSpatialAnchor.LoadUnboundSharedAnchorsAsync(new Guid(state.GroupUuid.ToString()), unbound);
                if (!Current(state, capturedGeneration, epoch, capturedRunner)) return;
                if (!result.Success) throw new InvalidOperationException("Shared anchor load failed: " + result.Status);
                bool found = false;
                foreach (var item in unbound)
                {
                    if (item.Uuid != new Guid(state.AnchorUuid.ToString())) continue;
                    if (!item.Localized && !await item.LocalizeAsync(15))
                        throw new InvalidOperationException("Shared anchor localization timed out.");
                    if (!Current(state, capturedGeneration, epoch, capturedRunner)) return;
                    if (!item.TryGetPose(out Pose pose)) throw new InvalidOperationException("Shared anchor pose unavailable.");
                    var go = new GameObject("ColocationAnchor_" + epoch);
                    go.transform.SetPositionAndRotation(pose.position, pose.rotation);
                    candidate = go.AddComponent<OVRSpatialAnchor>();
                    item.BindTo(candidate);
                    found = true;
                    break;
                }
                if (!found) throw new InvalidOperationException("Published anchor UUID was not returned by Meta.");
            }
            if (!Current(state, capturedGeneration, epoch, capturedRunner)) return;
            mruk.EnableWorldLock = true;
            mruk.SetCustomWorldLockAnchor(candidate, new Pose(state.HostPosition, state.HostRotation));
            appliedAnchor = candidate;
            for (int i = 0; i < 100; i++)
            {
                await Task.Delay(100);
                if (!Current(state, capturedGeneration, epoch, capturedRunner)) return;
                if (!candidate.Localized || !mruk.IsWorldLockActive || !Application.isFocused) continue;
                if (Vector3.Distance(rig.centerEyeAnchor.position, activeHead.position) > 0.03f) continue;
                localAnchor = candidate;
                candidate = null;
                localReady = true;
                return;
            }
            throw new InvalidOperationException("World Lock or active camera alignment did not become ready.");
        }
        catch (Exception ex)
        {
            if (Current(state, capturedGeneration, epoch, capturedRunner))
            {
                localReady = false;
                if (mruk != null) mruk.EnableWorldLock = false;
                SetStatus("Alignment failed; retry required");
                Debug.LogWarning("[SharedColocation] " + ex.Message);
            }
        }
        finally
        {
            if (candidate != null)
            {
                if (appliedAnchor == candidate && mruk != null)
                {
                    mruk.SetCustomWorldLockAnchor(null, Pose.identity);
                    mruk.EnableWorldLock = false;
                    appliedAnchor = null;
                }
                Destroy(candidate.gameObject);
            }
        }
    }
#endif

    private void ResetLocal(string status)
    {
        generation++;
        resetFrame = Time.frameCount;
        localReady = false;
        reportedReady = false;
        attemptStarted = false;
        if (mruk != null)
        {
            // This scene uses no default room anchor. Solo has no shared transform.
            if (appliedAnchor != null) mruk.SetCustomWorldLockAnchor(null, Pose.identity);
            mruk.EnableWorldLock = false;
        }
        appliedAnchor = null;
        if (localAnchor != null) Destroy(localAnchor.gameObject);
        localAnchor = null;
        SetStatus(status);
    }

    private void SetStatus(string value)
    {
        if (Status == value) return;
        Status = value;
        Debug.Log("[SharedColocation] " + value);
    }
}
