using System;
using System.Collections;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Unity.Robotics.ROSTCPConnector;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>Common-APK profile, local-only permission snapshot, and English diagnostics.</summary>
[DefaultExecutionOrder(-32000)]
public sealed class ShareInputRuntime : MonoBehaviour
{
    public const string ProfileFile="share_input_2x2_profile.json";
    public const string BuildId="INPUT2X2-20261120_144300";
    public static ShareInputRuntime Instance { get; private set; }
    static string profilePath, loadedJson;
    ShareInputProfile acceptedIdentity;
    PhotonFusionSharedRoomBootstrap bootstrap;
    PhotonSharedMRLoginPanel login;
    handPosePublisher palm;
    PinchDistanceGripperController gripper;
    RightHandMecanumControl mecanum;
    ShareInputWorldLock worldLock;
    ROSConnection ros;
    Task modeTask=Task.CompletedTask;
    int modeRequest;
    bool sessionFaulted;
    bool focused=true, initialized, lastStartPalm;
    float nextPoll, nextLog;
    string runtimeError=string.Empty;
    Text hudText;
    GameObject hud;
    StreamWriter diagnostics;
    int rosCount;
    bool duplicateSources;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
    static void LoadBeforeScene()
    {
        RosTransportHooks.Reset(); Instance=null; loadedJson=null;
        profilePath=Path.Combine(Application.persistentDataPath,ProfileFile);
        // Other Editor scenes retain their prior behavior unless a profile is explicitly installed.
        bool managed=Application.platform == RuntimePlatform.Android || File.Exists(profilePath);
        ShareInputSession.Initialize(managed);
        if (!managed) return;
        try {
            loadedJson=File.ReadAllText(profilePath);
            var profile=JsonUtility.FromJson<ShareInputProfile>(loadedJson);
            string reason=string.Empty;
            if (profile == null || !profile.Validate(out reason))
                throw new InvalidDataException(profile == null ? "Empty input profile." : reason);
            ShareInputSession.SetProfile(profile);
            if (profile.mode == "Shared") RosTopicProvider.SelectSharedMode();
        } catch (Exception ex) { ShareInputSession.SetProfile(null,"Input profile: "+ex.Message); }
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Create()
    {
        if (!ShareInputSession.Managed) return;
        var go=new GameObject("SHARE Input Transport"); DontDestroyOnLoad(go); go.AddComponent<ShareInputRuntime>();
    }
    void Awake()
    {
        if (Instance != null && Instance != this) { enabled=false; return; }
        Instance=this; focused=Application.isFocused;
        worldLock=gameObject.AddComponent<ShareInputWorldLock>();
    }
    IEnumerator Start()
    {
        // Allow the existing scene's Awake/Start methods to retain their initialization order.
        yield return null; yield return null;
        bootstrap=FindObjectOfType<PhotonFusionSharedRoomBootstrap>();
        login=FindObjectOfType<PhotonSharedMRLoginPanel>();
        palm=FindObjectOfType<handPosePublisher>(true);
        gripper=FindObjectOfType<PinchDistanceGripperController>(true);
        mecanum=FindObjectOfType<RightHandMecanumControl>(true);
        ros=ROSConnection.GetOrCreateInstance();
        if (bootstrap != null) bootstrap.autoJoinOnStart=false;
        acceptedIdentity=ShareInputSession.Profile;
        OpenLog(); CreateHud(); initialized=true;
        ApplyProfile(true);
    }
    void OpenLog()
    {
        try {
            string folder=Path.Combine(Application.persistentDataPath,"Input2x2Logs"); Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,BuildId+"_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff")+".jsonl");
            diagnostics=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read));
            diagnostics.AutoFlush=true;
            Debug.Log("[ShareInput] Diagnostic file="+path);
        } catch(Exception ex) { Debug.LogWarning("[ShareInput] Cannot save diagnostics: "+ex.Message); }
    }
    void Update()
    {
        if (!initialized) return;
        if (Time.realtimeSinceStartup >= nextPoll) { nextPoll=Time.realtimeSinceStartup+1; PollProfile(); CountSources(); }
        ShareInputSession.Refresh(ros,focused && Application.isFocused,worldLock.Ready,worldLock.Revision,rosCount,duplicateSources,
            !worldLock.RequiresCalibration,modeTask.IsCompleted && !sessionFaulted);
        if (Time.realtimeSinceStartup >= nextLog) { nextLog=Time.realtimeSinceStartup+1; Emit(); }
    }
    void CountSources()
    {
        rosCount=FindObjectsOfType<ROSConnection>().Length;
        duplicateSources=CountActive<handPosePublisher>()>1 || CountActive<PinchDistanceGripperController>()>1
            || CountActive<RightHandMecanumControl>()>1 || CountActive<airTapPublisher>()>0;
    }
    static int CountActive<T>() where T : Behaviour {
        int count=0; foreach(var value in FindObjectsOfType<T>()) if(value.isActiveAndEnabled) count++; return count;
    }
    void PollProfile()
    {
        try {
            string json=File.ReadAllText(profilePath);
            if (json == loadedJson) return;
            loadedJson=json;
            var next=JsonUtility.FromJson<ShareInputProfile>(json);
            string reason=string.Empty;
            if (next == null || !next.Validate(out reason))
                throw new InvalidDataException(next == null ? "Empty profile." : reason);
            if (acceptedIdentity != null && !acceptedIdentity.SameIdentityAndEndpoint(next))
                throw new InvalidDataException("Identity, endpoint or test ID changed. Restart the app to apply it.");
            var previous=ShareInputSession.Profile;
            acceptedIdentity=next;
            ShareInputSession.SetProfile(next); runtimeError=string.Empty;
            bool sessionChange=previous == null || previous.mode != next.mode || previous.autoJoin != next.autoJoin || previous.room != next.room;
            ApplyProfile(sessionChange);
        } catch (Exception ex) {
            runtimeError=ex.Message; ShareInputSession.SetProfile(null,"Invalid input profile: "+ex.Message);
        }
    }
    void ApplyProfile(bool sessionChange)
    {
        var profile=ShareInputSession.Profile;
        if (profile == null) return;
        worldLock.Configure(profile.worldLock,bootstrap);
        if (profile.startPalm && !lastStartPalm) palm?.BeginLeftPalmPosePublishWithDelay();
        if (!profile.startPalm && lastStartPalm) palm?.StopLeftPalmPosePublish();
        lastStartPalm=profile.startPalm;
        if (sessionChange) ChangeMode(profile.mode,profile.autoJoin);
        if (hud != null) hud.SetActive(profile.showHud);
    }
    public void JoinShared() { ChangeMode("Shared",true); }
    public void LeaveShared() { ChangeMode("Shared",false); }
    public void SelectSolo() { ChangeMode("Solo",false); }
    async void ChangeMode(string mode,bool join)
    {
        Task previous=modeTask; int request=++modeRequest;
        sessionFaulted=false; ShareInputSession.PauseActive("Session change requested.");
        modeTask=ChangeAfterPrevious(previous,request,mode,join);
        try { await modeTask; } catch(Exception ex) { if(request==modeRequest) sessionFaulted=true; runtimeError=ex.Message; Debug.LogWarning("[ShareInput] Session change: "+ex.Message); }
    }
    async Task ChangeAfterPrevious(Task previous,int request,string mode,bool join)
    {
        try { await previous; } catch { /* The latest explicit mode selection may recover a failed join. */ }
        if (request==modeRequest) await ChangeModeAsync(mode,join);
    }
    async Task ChangeModeAsync(string mode,bool join)
    {
        if (bootstrap == null) throw new InvalidOperationException("Photon bootstrap is missing.");
        if (mode == "Solo") { await bootstrap.UseSoloMode(); return; }
        RosTopicProvider.SelectSharedMode();
        if (!join) { await bootstrap.LeaveRoomAsync(); return; }
        var profile=ShareInputSession.Profile;
        if (profile == null) throw new InvalidOperationException("A valid input profile is required.");
        if (bootstrap.IsRunning && bootstrap.DebugRoomName != profile.room) await bootstrap.LeaveRoomAsync();
        if (login != null) {
            login.defaultSettings=profile.SessionSettings();
            if (profile.Participant == SharedMRParticipantId.User1) login.SelectUser1Participant(); else login.SelectUser2Participant();
            login.SelectAmirRobot(); login.ResetStartRequest();
            await login.StartSessionWithSettings(profile.SessionSettings());
        } else await bootstrap.StartSharedRoom(profile.SessionSettings());
    }
    public async void ReconnectRos()
    {
        if (ros == null) return;
        ShareInputSession.PauseActive("ROS reconnect requested.");
        try { await ros.ReconnectAsync(); } catch(Exception ex) { runtimeError=ex.Message; }
    }
    public void ToggleArm()
    {
        var profile=ShareInputSession.Profile; if (profile == null) return;
        var copy=JsonUtility.FromJson<ShareInputProfile>(JsonUtility.ToJson(profile)); copy.armInputs=!profile.armInputs;
        ShareInputSession.SetProfile(copy);
        Debug.Log("[ShareInput] Operator inputs "+(copy.armInputs ? "armed" : "disarmed"));
    }
    public void TogglePalm() {
        if (palm == null) return;
        if (palm.PublishEnabled || palm.IsPublishStartPending) palm.StopLeftPalmPosePublish(); else palm.BeginLeftPalmPosePublishWithDelay();
    }
    void OnApplicationFocus(bool value) { focused=value; if (!value) ShareInputSession.PauseActive("Headset focus paused."); }
    void OnApplicationPause(bool value) { focused=!value; if (value) ShareInputSession.PauseActive("Headset paused."); }
    void OnDestroy() { diagnostics?.Dispose(); if(Instance == this) Instance=null; }

    [Serializable] sealed class Record
    {
        public string buildId,testId,stage,utc,quest,profileSerial,metaUsername,mode,expectedParticipant,
            participant,role,robotTarget,photonRoom,photonStatus,endpoint,reason,error,worldLockStatus;
        public bool inputsArmed,focused,runnerRunning,rosThread,tcpConnected,protocolConfirmed,rosError,
            duplicateSources,worldLockRequested,alignmentReady,calibrationConfirmed,palmEnabled,palmStartPending,palmTracked;
        public int connectionEpoch,rosConnectionCount,alignmentRevision;
        public long permissionEpoch,palmCalls;
        public ShareInputMetrics.Sample[] channels;
    }
    void Emit()
    {
        var p=ShareInputSession.Profile; var local=NetworkUserAvatar.Local;
        var r=new Record { buildId=BuildId,testId=p?.testId,stage=p?.stage,utc=DateTimeOffset.UtcNow.ToString("o"),
            quest=p?.quest,profileSerial=p?.serial,metaUsername=p?.metaUsername,expectedParticipant=p?.participant,
            mode=RosTopicProvider.SharedModeSelected ? "Shared" : "Solo",participant=local != null && local.IsNetworkStateReady ? local.ParticipantId.ToString() : "Unassigned",
            role=local != null && local.IsNetworkStateReady ? local.CurrentRole.ToString() : "Unknown",
            robotTarget=local != null && local.IsNetworkStateReady ? local.RobotTarget.ToString() : "Unknown",
            photonRoom=bootstrap != null ? bootstrap.DebugRoomName : "Missing",photonStatus=bootstrap != null ? bootstrap.LastJoinStatus : "Missing",
            endpoint=ros != null ? ros.RosIPAddress+":"+ros.RosPort : "Missing",reason=ShareInputSession.CurrentReason,
            error=runtimeError,inputsArmed=p != null && p.armInputs,focused=focused,
            runnerRunning=bootstrap != null && bootstrap.IsRunning,rosThread=ros != null && ros.HasConnectionThread,
            tcpConnected=ros != null && ros.IsTransportConnected,protocolConfirmed=ros != null && ros.ProtocolConfirmed,
            rosError=ros == null || ros.HasConnectionError,connectionEpoch=ros != null ? ros.ConnectionEpoch : -1,
            rosConnectionCount=rosCount,duplicateSources=duplicateSources,permissionEpoch=ShareInputSession.Epoch,
            worldLockRequested=p != null && p.worldLock,alignmentReady=worldLock.Ready,calibrationConfirmed=worldLock.CalibrationConfirmed,
            alignmentRevision=worldLock.Revision,worldLockStatus=worldLock.Controller != null ? worldLock.Controller.Status : worldLock.Error,
            palmEnabled=palm != null && palm.PublishEnabled,palmStartPending=palm != null && palm.IsPublishStartPending,
            palmTracked=palm != null && palm.ObservedLeftPalmTracked,palmCalls=palm != null ? palm.PublishCalls : 0,
            channels=ShareInputMetrics.Snapshot() };
        string json=JsonUtility.ToJson(r);
        Debug.Log("[ShareInput] SAMPLE "+json);
        try { diagnostics?.WriteLine(json); } catch(Exception ex) { runtimeError="Diagnostic write failed: "+ex.Message; }
        if (hudText != null) {
            var text=new StringBuilder();
            text.AppendLine("SHARE Input 2x2 | "+(p?.quest ?? "PROFILE REQUIRED")+" | "+r.mode);
            text.AppendLine((p?.participant ?? "Unassigned")+" -> "+r.endpoint+" | "+r.photonStatus);
            text.AppendLine("TCP: "+r.tcpConnected+" ROS2: "+r.protocolConfirmed+" | Armed: "+r.inputsArmed);
            foreach(var c in r.channels) text.AppendLine(c.key+" enqueue/write: "+c.enqueued+"/"+c.streamWrites+" | "+c.sourceState);
            text.AppendLine(string.IsNullOrEmpty(r.reason) ? "Local input ready (PC receipt unverified)" : r.reason);
            if (r.worldLockRequested) text.AppendLine(r.worldLockStatus+" | ROS calibration: "+r.calibrationConfirmed);
            if (!string.IsNullOrEmpty(runtimeError)) text.AppendLine(runtimeError);
            hudText.text=text.ToString();
        }
    }
    void CreateHud()
    {
        Camera camera=Camera.main; if (camera == null) return;
        hud=new GameObject("Input Transport Status",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),
            typeof(GraphicRaycaster),typeof(TrackedDeviceGraphicRaycaster));
        hud.transform.SetParent(camera.transform,false); hud.transform.localPosition=new Vector3(-0.34f,0.12f,1f);
        hud.transform.localScale=Vector3.one*0.0007f;
        var canvas=hud.GetComponent<Canvas>(); canvas.renderMode=RenderMode.WorldSpace; canvas.worldCamera=camera;
        hud.GetComponent<RectTransform>().sizeDelta=new Vector2(620,500);
        var background=hud.AddComponent<Image>(); background.color=new Color(.015f,.035f,.06f,.86f);
        hudText=MakeText(hud.transform,"Status",new Vector2(600,310),new Vector2(0,85),20);
        Button("Arm / Disarm",-200,-100,ToggleArm); Button("Palm Start / Stop",0,-100,TogglePalm);
        Button("ROS Reconnect",200,-100,ReconnectRos); Button("Join Shared",-200,-155,JoinShared);
        Button("Leave Shared",0,-155,LeaveShared); Button("Solo",200,-155,SelectSolo);
        Button("Confirm ROS calibration",-110,-210,worldLock.ConfirmCalibration,270);
        Button("Retry alignment",180,-210,()=>worldLock.Controller?.RetryAlignment(),220);
    }
    void Button(string title,float x,float y,UnityEngine.Events.UnityAction action,float width=190)
    {
        var go=new GameObject(title,typeof(RectTransform),typeof(Image),typeof(Button)); go.transform.SetParent(hud.transform,false);
        var rect=go.GetComponent<RectTransform>(); rect.sizeDelta=new Vector2(width,44); rect.anchoredPosition=new Vector2(x,y);
        go.GetComponent<Image>().color=new Color(.08f,.22f,.32f,1); go.GetComponent<Button>().onClick.AddListener(action);
        MakeText(go.transform,"Label",rect.sizeDelta,Vector2.zero,18).text=title;
    }
    static Text MakeText(Transform parent,string name,Vector2 size,Vector2 position,int fontSize)
    {
        var label=new GameObject(name,typeof(RectTransform),typeof(Text)).GetComponent<Text>(); label.transform.SetParent(parent,false);
        label.rectTransform.sizeDelta=size; label.rectTransform.anchoredPosition=position;
        label.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); label.fontSize=fontSize; label.color=Color.white;
        label.alignment=TextAnchor.MiddleLeft; label.raycastTarget=false; return label;
    }
}
