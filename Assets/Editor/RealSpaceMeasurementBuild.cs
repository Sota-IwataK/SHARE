#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>Builds an OFF-by-default measurement scene copy. No install or player execution.</summary>
public static class RealSpaceMeasurementBuild
{
    [Serializable] public sealed class SourceEntry { public string path, sha256; }
    [Serializable] public sealed class Provenance {
        public string git_head, branch, unity_version, fusion_version, measurement_scene;
        public string source_note = "Dirty working tree is represented by source hashes; HEAD alone is not binary identity.";
        public bool includes_photon_bottle_ros_telemetry;
        public SourceEntry[] sources;
    }
    [Serializable] public sealed class BuildEvidence {
        public string result, apk_path, apk_sha256, build_guid, provenance_asset, provenance_sha256;
        public int errors, warnings;
    }
    [MenuItem("SHARE/RealSpace Measurement/Build New Android Development Copy")]
    public static void BuildAndroid()
    {
        if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            throw new InvalidOperationException("Scene copy build cancelled.");
        string id=DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ")+"_"+Guid.NewGuid().ToString("N");
        string sceneDirectory="Assets/Scenes/RealSpaceMeasurement/"+id;
        Directory.CreateDirectory(sceneDirectory);
        string scenePath=sceneDirectory+"/measurement.unity";
        File.Copy("Assets/Scenes/main.unity",scenePath,false);
        string provenancePath=sceneDirectory+"/source_provenance.json";
        File.WriteAllText(provenancePath,"{}");
        AssetDatabase.Refresh();
        var scene=EditorSceneManager.OpenScene(scenePath,OpenSceneMode.Single);
        var owner=new GameObject("RealSpace Measurement (OFF)");
        var logger=owner.AddComponent<RealSpaceMeasurementLogger>();
        logger.enableMeasurement=false;
        logger.calibrationDocument=AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/MeasurementTemplates/realspace_calibration.json");
        logger.buildProvenance=AssetDatabase.LoadAssetAtPath<TextAsset>(provenancePath);
        logger.detection=UnityEngine.Object.FindFirstObjectByType<DetectedBottlePoseSubscriber>();
        bool includeTelemetry=Array.IndexOf(Environment.GetCommandLineArgs(),"-withPhotonBottleTelemetry")>=0;
        PhotonBottleRosTelemetryPublisher telemetry=null;
        if(includeTelemetry){telemetry=owner.AddComponent<PhotonBottleRosTelemetryPublisher>();telemetry.enablePublishing=false;telemetry.measurement=logger;}
        Camera view=Camera.main;
        if(view!=null) {
            logger.centerEye=view.transform; // Candidate only; confirmation stays false in configuration.
            CreateHud(logger,view.transform);
            if(telemetry!=null){
                var panel=new GameObject("ROS Measurement Controls",typeof(RectTransform),typeof(Canvas),typeof(TrackedDeviceGraphicRaycaster));
                panel.transform.SetParent(view.transform,false);panel.transform.localPosition=new Vector3(.34f,-.16f,1f);panel.transform.localScale=Vector3.one*.001f;
                panel.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
                panel.GetComponent<RectTransform>().sizeDelta=new Vector2(450,320);
                AddButton(panel.transform,"Start ROS",-100,telemetry.ArmAndStartPublishing);AddButton(panel.transform,"Stop ROS",100,telemetry.StopPublishing);
            }
        }
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene,scenePath);
        var paths=new List<string> { scenePath, "ProjectSettings/ProjectSettings.asset", "ProjectSettings/ProjectVersion.txt", "Packages/manifest.json", "Packages/packages-lock.json" };
        paths.AddRange(Directory.GetFiles("Assets/Scripts","*.cs",SearchOption.AllDirectories));
        paths.AddRange(Directory.GetFiles("Assets/Resources","*.prefab",SearchOption.AllDirectories));
        paths.AddRange(Directory.GetFiles("Assets/Prefabs/PhotonSharedMR","*.prefab",SearchOption.AllDirectories));
        paths.Add("Assets/MeasurementTemplates/realspace_calibration.json");
        var entries=new List<SourceEntry>();
        foreach(string path in paths) if(File.Exists(path)) entries.Add(new SourceEntry {path=path.Replace('\\','/'),sha256=MeasurementArchive.HashFile(path)});
        var provenance=new Provenance {git_head=Git("rev-parse HEAD"),branch=Git("branch --show-current"),unity_version=Application.unityVersion,
            fusion_version=typeof(Fusion.NetworkRunner).Assembly.GetName().Version.ToString(),measurement_scene=scenePath,sources=entries.ToArray(),includes_photon_bottle_ros_telemetry=includeTelemetry};
        File.WriteAllText(provenancePath,JsonUtility.ToJson(provenance,true));
        AssetDatabase.ImportAsset(provenancePath,ImportAssetOptions.ForceUpdate);
        string outputDirectory=Path.Combine("Builds","RealSpaceMeasurement",id);
        Directory.CreateDirectory(outputDirectory);
        string apk=Path.Combine(outputDirectory,"SHARE-RealSpace-Development.apk");
        if(!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android,BuildTarget.Android))
            throw new InvalidOperationException("Android Build Support unavailable.");
        var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions {scenes=new[]{scenePath},locationPathName=apk,target=BuildTarget.Android,options=BuildOptions.Development});
        var evidence=new BuildEvidence {result=report.summary.result.ToString(),apk_path=Path.GetFullPath(apk),
            apk_sha256=File.Exists(apk)?MeasurementArchive.HashFile(apk):null,build_guid=report.summary.guid.ToString(),
            errors=report.summary.totalErrors,warnings=report.summary.totalWarnings,provenance_asset=provenancePath,
            provenance_sha256=MeasurementArchive.HashFile(provenancePath)};
        File.WriteAllText(Path.Combine(outputDirectory,"build_evidence.json"),JsonUtility.ToJson(evidence,true));
        Debug.Log("[RealSpaceMeasurementBuild] "+JsonUtility.ToJson(evidence));
        if(report.summary.result!=BuildResult.Succeeded) throw new InvalidOperationException("Development build failed; see build evidence and Editor log.");
    }

    private static void CreateHud(RealSpaceMeasurementLogger logger,Transform view)
    {
        var panel=new GameObject("Measurement HUD",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(TrackedDeviceGraphicRaycaster));
        panel.transform.SetParent(view,false);
        panel.transform.localPosition=new Vector3(-.33f,.03f,1f);
        panel.transform.localScale=Vector3.one*.001f;
        panel.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
        panel.GetComponent<RectTransform>().sizeDelta=new Vector2(600,310);
        var label=new GameObject("Status",typeof(RectTransform),typeof(TextMeshProUGUI));
        label.transform.SetParent(panel.transform,false);
        var rect=label.GetComponent<RectTransform>(); rect.sizeDelta=new Vector2(580,220);rect.anchoredPosition=new Vector2(0,35);
        var text=label.GetComponent<TextMeshProUGUI>(); text.text="Measurement OFF\nLoad configuration and calibration; Arm, Start, Stop / ZIP";
        text.fontSize=18;text.raycastTarget=false;
        logger.statusHud=text;
        AddButton(panel.transform,"Arm",-200,logger.ArmMeasurement);
        AddButton(panel.transform,"Start",0,logger.BeginRecording);
        AddButton(panel.transform,"Stop / ZIP",200,logger.EndRecording);
    }
    private static void AddButton(Transform parent,string title,float x,UnityEngine.Events.UnityAction action)
    {
        var button=new GameObject(title,typeof(RectTransform),typeof(Image),typeof(Button));button.transform.SetParent(parent,false);
        var rect=button.GetComponent<RectTransform>();rect.sizeDelta=new Vector2(180,65);rect.anchoredPosition=new Vector2(x,-115);
        button.GetComponent<Image>().color=new Color(.12f,.22f,.3f,.95f);
        UnityEventTools.AddPersistentListener(button.GetComponent<Button>().onClick,action);
        var label=new GameObject("Label",typeof(RectTransform),typeof(TextMeshProUGUI));label.transform.SetParent(button.transform,false);
        label.GetComponent<RectTransform>().sizeDelta=rect.sizeDelta;
        var text=label.GetComponent<TextMeshProUGUI>();text.text=title;text.fontSize=22;text.alignment=TextAlignmentOptions.Center;text.raycastTarget=false;
    }
    private static string Git(string arguments)
    {
        var info=new System.Diagnostics.ProcessStartInfo("git",arguments){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        using(var process=System.Diagnostics.Process.Start(info)){string output=process.StandardOutput.ReadToEnd();process.WaitForExit();if(process.ExitCode!=0)throw new InvalidOperationException("git provenance failed");return output.Trim();}
    }
}
#endif
