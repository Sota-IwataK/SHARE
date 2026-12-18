using System;
using Meta.XR.MRUtilityKit;
using Unity.XR.CoreUtils;
using UnityEngine;

/// <summary>Optional, reversible tracking-space adapter. ROS calibration remains separate.</summary>
public sealed class ShareInputWorldLock : MonoBehaviour
{
    public WorldLockColocationController Controller { get; private set; }
    public bool Configured { get; private set; }
    public bool CalibrationConfirmed { get; private set; }
    public bool RequiresCalibration { get; private set; }
    public string Error { get; private set; } = "World Lock is disabled.";
    public int Revision { get; private set; }
    public int LocalGeneration => Controller != null ? Controller.AlignmentGeneration : -1;
    public bool Ready => Configured && Controller != null && Controller.SpatialOperationsReady && CalibrationConfirmed;
    XROrigin origin;
    Transform oldParent;
    Vector3 oldPosition, oldScale, oldFloorOffset;
    Quaternion oldRotation;
    XROrigin.TrackingOriginMode oldMode;
    float oldYOffset;
    OVRManager manager;
    OVRManager.TrackingOrigin oldOvrMode;
    GameObject rigObject, mrukObject;
    int observedGeneration=-1;

    public void Configure(bool enabled, PhotonFusionSharedRoomBootstrap bootstrap)
    {
        if (enabled == Configured) return;
        ShareInputSession.Invalidate("Tracking space changed; confirm ROS calibration.");
        CalibrationConfirmed=false; RequiresCalibration=true; Revision++;
        if (!enabled) { Restore(); return; }
        try {
            if (FindObjectsOfType<OVRCameraRig>().Length != 0 || MRUK.Instance != null)
                throw new InvalidOperationException("An existing OVRCameraRig or MRUK requires explicit integration review.");
            origin=FindObjectOfType<XROrigin>();
            manager=FindObjectOfType<OVRManager>();
            if (origin == null || origin.Camera == null || manager == null || bootstrap == null)
                throw new InvalidOperationException("XROrigin, active camera, OVRManager or bootstrap is missing.");
            Transform root=origin.transform;
            if (root.lossyScale != Vector3.one)
                throw new InvalidOperationException("World Lock requires a unit-scale tracking origin.");
            oldParent=root.parent; oldPosition=root.localPosition; oldRotation=root.localRotation; oldScale=root.localScale;
            oldMode=origin.RequestedTrackingOriginMode; oldYOffset=origin.CameraYOffset;
            oldFloorOffset=origin.CameraFloorOffsetObject.transform.localPosition;
            oldOvrMode=manager.trackingOriginType;
            rigObject=new GameObject("Input World Lock Rig"); rigObject.SetActive(false);
            rigObject.transform.SetParent(oldParent,false);
            rigObject.transform.SetLocalPositionAndRotation(oldPosition,oldRotation);
            var rig=rigObject.AddComponent<OVRCameraRig>();
            rig.disableEyeAnchorCameras=true; rig.EnsureGameObjectIntegrity();
            foreach (var camera in rig.GetComponentsInChildren<Camera>(true)) { camera.enabled=false; camera.tag="Untagged"; }
            foreach (var listener in rig.GetComponentsInChildren<AudioListener>(true)) listener.enabled=false;
            root.SetParent(rig.trackingSpace,false); root.SetLocalPositionAndRotation(Vector3.zero,Quaternion.identity);
            origin.RequestedTrackingOriginMode=XROrigin.TrackingOriginMode.Floor;
            origin.CameraYOffset=0; origin.CameraFloorOffsetObject.transform.localPosition=Vector3.zero;
            manager.trackingOriginType=OVRManager.TrackingOrigin.FloorLevel;
            rigObject.SetActive(true);
            mrukObject=new GameObject("Input MRUK"); mrukObject.SetActive(false);
            var mruk=mrukObject.AddComponent<MRUK>();
            mruk.SceneSettings=new MRUK.MRUKSettings { LoadSceneOnStartup=false }; mruk.EnableWorldLock=false;
            mrukObject.SetActive(true);
            var controllerObject=new GameObject("Input Colocation"); controllerObject.SetActive(false);
            controllerObject.transform.SetParent(rigObject.transform,false);
            Controller=controllerObject.AddComponent<WorldLockColocationController>();
            Controller.bootstrap=bootstrap; Controller.rig=rig; Controller.activeHead=origin.Camera.transform; Controller.mruk=mruk;
            controllerObject.SetActive(true); Configured=true;
            Error="Waiting for local anchor alignment and ROS calibration confirmation.";
        } catch (Exception ex) { Error=ex.Message; Restore(); Debug.LogWarning("[ShareInput] World Lock: "+Error); }
    }
    void Update()
    {
        if (Configured && observedGeneration != LocalGeneration) {
            observedGeneration=LocalGeneration; CalibrationConfirmed=false; RequiresCalibration=true; Revision++;
            ShareInputSession.PauseActive("Anchor changed; confirm ROS calibration after alignment.");
        }
    }
    public void ConfirmCalibration()
    {
        if (Configured && (Controller == null || !Controller.SpatialOperationsReady)) return;
        CalibrationConfirmed=true; RequiresCalibration=false; Error=Configured ? string.Empty : "World Lock is disabled.";
        Debug.Log("[ShareInput] ROS calibration confirmed by operator for alignment generation "+LocalGeneration);
    }
    void Restore()
    {
        if (Controller != null) Controller.enabled=false;
        if (mrukObject != null) mrukObject.SetActive(false);
        if (origin != null && rigObject != null) {
            origin.transform.SetParent(oldParent,false);
            origin.transform.SetLocalPositionAndRotation(oldPosition,oldRotation); origin.transform.localScale=oldScale;
            origin.RequestedTrackingOriginMode=oldMode; origin.CameraYOffset=oldYOffset;
            origin.CameraFloorOffsetObject.transform.localPosition=oldFloorOffset;
            if (manager != null) manager.trackingOriginType=oldOvrMode;
        }
        // Only transient runtime objects are disposed. Scene and prefab files are untouched.
        if (mrukObject != null) Destroy(mrukObject);
        if (rigObject != null) { rigObject.SetActive(false); Destroy(rigObject); }
        Controller=null; rigObject=null; mrukObject=null;
        Configured=false;
    }
}
