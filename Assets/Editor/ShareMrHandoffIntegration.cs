#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ShareMr.Measurement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.Robotics.ROSTCPConnector;
using Fusion;

public static class ShareMrHandoffIntegration
{
    [Serializable] public sealed class RefInfo {public string hierarchy,globalId,type;public Vector3 localScale,worldScale;public string[] componentTypes;}
    [Serializable] public sealed class SceneInfo {
        public string scene,sceneGuid,publisherGlobalId,adapterGlobalId,observer,clockApi="Fusion.NetworkRunner.SimulationTime (tick-relative seconds)",clockEpochStatus="UNVERIFIED_DEFAULT_FALSE";
        public int existingRosConnectionCount;public RefInfo centerEye,origin;public RefInfo[] rosConnections,bottleCandidates;
        public string avatarPrefabGuid,bottlePrefabGuid;public bool publisherOff,adapterConfirmationFlagsOff;
        public string runtimeBindingStatus="BLOCKED: runtime User1 owner/network ID, bottle ID and existing connection must be explicitly bound; no joins performed";
    }
    [Serializable] public sealed class Report {public string head,unity,fusionAssembly,fusionFile,connector;public SceneInfo[] scenes;public string[] publicClockApis;}
    [Serializable] public sealed class Verification {public string scene;public bool savedOff,confirmationFlagsOff,bHasNoLocalHmd,noGuessedRuntimeBindings;public int bottleOrder,adapterOrder,publisherOrder;}
    [Serializable] public sealed class Verifications {public Verification[] scenes;}
    public static string Output()
    {
        var args=Environment.GetCommandLineArgs();for(int i=0;i<args.Length-1;i++)if(args[i]=="-handoffOutput")return args[i+1];
        return Path.Combine(Path.GetTempPath(),"share-handoff-"+Guid.NewGuid().ToString("N"));
    }
    private static string Hierarchy(Transform t)=>t==null?null:t.parent==null?t.name:Hierarchy(t.parent)+"/"+t.name;
    private static RefInfo Reference(Component c)=>c==null?null:new RefInfo{hierarchy=Hierarchy(c.transform),globalId=GlobalObjectId.GetGlobalObjectIdSlow(c).ToString(),type=c.GetType().FullName,localScale=c.transform.localScale,worldScale=c.transform.lossyScale,componentTypes=c.GetComponents<Component>().Where(x=>x!=null).Select(x=>x.GetType().FullName).ToArray()};
    private static IEnumerable<T> All<T>(Scene scene) where T:Component=>scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<T>(true));
    [MenuItem("SHARE/Measurement Handoff/Create OFF A and B Scene Copies")]
    public static void CreateSceneCopies()
    {
        string output=Output();Directory.CreateDirectory(output);
        string id="20261112_"+Guid.NewGuid().ToString("N");string folder="Assets/Scenes/MeasurementHandoff/"+id;Directory.CreateDirectory(folder);
        var reports=new List<SceneInfo>();
        foreach(var observer in new[]{Observer.A,Observer.B}){
            string path=folder+"/quest_"+observer.ToString().ToLowerInvariant()+".unity";
            File.Copy("Assets/Scenes/main.unity",path,false);AssetDatabase.Refresh();
            var scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Single);
            var bootstrap=All<PhotonFusionSharedRoomBootstrap>(scene).Single();
            var connections=All<ROSConnection>(scene).ToArray();
            var eye=bootstrap.headSource; // Serialized source reference, never Camera.main/name search.
            if(eye!=null){var texts=new List<string>();foreach(var component in eye.GetComponents<MonoBehaviour>())if(component!=null)texts.Add(component.GetType().FullName+"\n"+EditorJsonUtility.ToJson(component,true));File.WriteAllText(Path.Combine(output,"center_eye_components_"+observer+".txt"),string.Join("\n",texts));}
            var xrOrigin=eye!=null?eye.GetComponentInParent<Unity.XR.CoreUtils.XROrigin>():null;
            var owner=new GameObject("SHARE MR measurement handoff OFF");
            var publisher=owner.AddComponent<BottleMeasurementPublisher>();var adapter=owner.AddComponent<FusionBottleMeasurementAdapter>();
            publisher.measurementEnabled=false;publisher.observer=observer;publisher.existingConnection=connections.Length==1?connections[0]:null;
            adapter.publisher=publisher;adapter.centerEye=observer==Observer.A?eye:null;adapter.trackingOrigin=xrOrigin!=null?xrOrigin.transform:null;
            adapter.expectedRoom=bootstrap.roomName;
            // Dynamic Photon objects cannot be proved in Edit Mode. Leave references/confirmation false instead of guessing.
            EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene,path);
            var spawners=All<PhotonSharedBottleSpawner>(scene).ToArray();
            string avatarPath=AssetDatabase.GetAssetPath(bootstrap.networkUserAvatarPrefab);
            string bottlePath=spawners.Length==1?AssetDatabase.GetAssetPath(spawners[0].networkBottlePrefab):null;
            reports.Add(new SceneInfo {scene=path,sceneGuid=AssetDatabase.AssetPathToGUID(path),observer=observer.ToString(),
                publisherGlobalId=GlobalObjectId.GetGlobalObjectIdSlow(publisher).ToString(),adapterGlobalId=GlobalObjectId.GetGlobalObjectIdSlow(adapter).ToString(),
                existingRosConnectionCount=connections.Length,rosConnections=connections.Select(Reference).ToArray(),bottleCandidates=All<NetworkedSharedSceneObject>(scene).Select(Reference).ToArray(),
                centerEye=observer==Observer.A?Reference(eye):null,origin=Reference(xrOrigin),avatarPrefabGuid=AssetDatabase.AssetPathToGUID(avatarPath),
                bottlePrefabGuid=string.IsNullOrEmpty(bottlePath)?null:AssetDatabase.AssetPathToGUID(bottlePath),publisherOff=!publisher.measurementEnabled,
                adapterConfirmationFlagsOff=!adapter.referenceBindingConfirmed&&!adapter.bottleBindingConfirmed&&!adapter.clockEpochConfirmed&&!adapter.worldMappingConfirmed});
        }
        var assembly=typeof(NetworkRunner).Assembly;
        var clockApis=typeof(NetworkRunner).GetProperties(BindingFlags.Public|BindingFlags.Instance).Where(p=>p.Name.Contains("Time")||p.Name.Contains("Clock")).Select(p=>p.Name+":"+p.PropertyType.FullName).ToArray();
        var report=new Report{head=ReadGitHead(),unity=Application.unityVersion,fusionAssembly=assembly.GetName().Version.ToString(),
            fusionFile=System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion,connector=ROSConnection.k_Version,scenes=reports.ToArray(),publicClockApis=clockApis};
        File.WriteAllText(Path.Combine(output,"scene_audit.json"),JsonUtility.ToJson(report,true));
        File.WriteAllText(Path.Combine(output,"new_scene_directory.txt"),folder);
        Debug.Log("[HandoffIntegration] OFF scenes saved: "+folder+"; runtime bindings unresolved; no Play Mode/build/connection performed");
    }
    public static void VerifySavedSceneCopies()
    {
        string output=Output();var audit=JsonUtility.FromJson<Report>(File.ReadAllText(Path.Combine(output,"scene_audit.json")));
        var results=new List<Verification>();
        foreach(var record in audit.scenes){
            var scene=EditorSceneManager.OpenScene(record.scene,OpenSceneMode.Single);
            var publisher=All<BottleMeasurementPublisher>(scene).Single();var adapter=All<FusionBottleMeasurementAdapter>(scene).Single();
            var bottle=All<NetworkedSharedSceneObject>(scene).First();
            var result=new Verification{scene=record.scene,savedOff=!publisher.measurementEnabled,
                confirmationFlagsOff=!adapter.referenceBindingConfirmed&&!adapter.bottleBindingConfirmed&&!adapter.worldMappingConfirmed&&!adapter.clockEpochConfirmed,
                bHasNoLocalHmd=publisher.observer!=Observer.B||adapter.centerEye==null,
                noGuessedRuntimeBindings=publisher.existingConnection==null&&publisher.renderedBottle==null&&adapter.operatorAUser1==null&&adapter.targetBottle==null,
                bottleOrder=MonoImporter.GetExecutionOrder(MonoScript.FromMonoBehaviour(bottle)),
                adapterOrder=MonoImporter.GetExecutionOrder(MonoScript.FromMonoBehaviour(adapter)),
                publisherOrder=MonoImporter.GetExecutionOrder(MonoScript.FromMonoBehaviour(publisher))};
            results.Add(result);
            if(!result.savedOff||!result.confirmationFlagsOff||!result.bHasNoLocalHmd||!result.noGuessedRuntimeBindings||result.bottleOrder>=result.adapterOrder||result.adapterOrder>=result.publisherOrder)
                throw new InvalidOperationException("Saved scene or execution order verification failed: "+JsonUtility.ToJson(result));
        }
        File.WriteAllText(Path.Combine(output,"scene_verification.json"),JsonUtility.ToJson(new Verifications{scenes=results.ToArray()},true));
    }
    private static string ReadGitHead()
    {
        var info=new System.Diagnostics.ProcessStartInfo("git","rev-parse HEAD"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        using(var p=System.Diagnostics.Process.Start(info)){string text=p.StandardOutput.ReadToEnd();p.WaitForExit();return text.Trim();}
    }
}
#endif
