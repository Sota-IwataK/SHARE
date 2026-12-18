#if UNITY_EDITOR && FUSION_WEAVER && FUSION2
using System;
using System.IO;
using System.Security.Cryptography;
using Fusion;
using Fusion.Editor;
using UnityEditor;
using UnityEditor.Android;
using System.Collections.Generic;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Explicit copied-scene build. Never runs the scene configurator or deletes old outputs.</summary>
public static class ShareInputBuild
{
    public const string ScenePath="Assets/Scenes/main_input_2x2.unity";
    public const string PackageId="com.DefaultCompany.MRTKv3IRTMRO";
    public static bool Building { get; private set; }
    public static void Prepare()
    {
        const string source="Assets/Scenes/main.unity";
        string before=Hash(source);
        if (!File.Exists(ScenePath) && !AssetDatabase.CopyAsset(source,ScenePath)) throw new IOException("Cannot copy main scene.");
        var scene=EditorSceneManager.OpenScene(ScenePath,OpenSceneMode.Single);
        var bootstrap=UnityEngine.Object.FindObjectOfType<PhotonFusionSharedRoomBootstrap>();
        var team=UnityEngine.Object.FindObjectOfType<SharedTeamControlStateNetwork>();
        if (bootstrap == null || team == null || team.GetComponent<NetworkObject>() == null)
            throw new InvalidOperationException("Expected existing Shared bootstrap and Team NetworkObject.");
        if (team.GetComponent<SharedColocationStateNetwork>() == null) team.gameObject.AddComponent<SharedColocationStateNetwork>();
        foreach(var root in scene.GetRootGameObjects())
            foreach(var transform in root.GetComponentsInChildren<Transform>(true))
                if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject)>0)
                    throw new InvalidOperationException("Missing script: "+transform.name);
        NetworkObjectPostprocessor.BakeScene(scene);
        EditorSceneManager.SaveScene(scene); AssetDatabase.SaveAssets();
        if (Hash(source)!=before) throw new InvalidOperationException("Original main scene changed.");
        Debug.Log("[ShareInputBuild] Prepared variant; original main SHA256="+before);
    }
    public static void BuildAndroid()
    {
        if (Application.unityVersion!="6000.5.1f1") throw new InvalidOperationException("Use Unity 6000.5.1f1.");
        string[] args=Environment.GetCommandLineArgs(); int index=Array.IndexOf(args,"-shareInputApk");
        if (index<0 || index+1>=args.Length) throw new ArgumentException("Specify fresh -shareInputApk path.");
        string apk=Path.GetFullPath(args[index+1]);
        if (File.Exists(apk)) throw new IOException("Refusing to overwrite APK: "+apk);
        Directory.CreateDirectory(Path.GetDirectoryName(apk));
        if(!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android,BuildTarget.Android)) throw new InvalidOperationException("Android Build Support is missing.");
        if (PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android)!=PackageId) throw new InvalidOperationException("Unexpected package identity.");
        var tools=new ToolsScope();
        try {
            tools.SelectInstalled(); Prepare(); Building=true;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android,ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures=AndroidArchitecture.ARM64;
            var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes=new[]{ScenePath},locationPathName=apk,
                target=BuildTarget.Android,options=BuildOptions.Development });
            var evidence=new Evidence { result=report.summary.result.ToString(),errors=report.summary.totalErrors,
                warnings=report.summary.totalWarnings,unity=Application.unityVersion,buildId=ShareInputRuntime.BuildId,
                buildGuid=report.summary.guid.ToString(),utc=DateTimeOffset.UtcNow.ToString("o"),apk=apk,
                package=PackageId,scene=ScenePath,mainSha256=Hash("Assets/Scenes/main.unity"),sceneSha256=Hash(ScenePath),
                apkSha256=File.Exists(apk)?Hash(apk):null,metaCore="209.0.0",mruk="209.0.0",fusion="2.0.12.0",
                rosConnector="0.7.1-preview (embedded patch)",
                profileA=$"User1 -> {ShareInputProfile.QuestARosIp}:10000",
                profileB=$"User2 -> {ShareInputProfile.QuestBRosIp}:10000" };
            string resultPath=apk+".build.json"; if(File.Exists(resultPath)) throw new IOException("Evidence path already exists.");
            File.WriteAllText(resultPath,JsonUtility.ToJson(evidence,true)); Debug.Log("[ShareInputBuild] "+JsonUtility.ToJson(evidence));
            if(report.summary.result!=BuildResult.Succeeded || report.summary.totalErrors!=0) throw new InvalidOperationException("Android build failed.");
        } finally { Building=false; tools.Dispose(); }
    }
    sealed class ToolsScope : IDisposable
    {
        readonly string[] boolKeys={"SdkUseEmbedded","NdkUseEmbedded","JdkUseEmbedded","GradleUseEmbedded"};
        readonly string[] stringKeys={"AndroidSdkRoot","AndroidNdkRootR27C","Jdk17Path","GradlePath"};
        readonly Dictionary<string,bool> present=new Dictionary<string,bool>();
        readonly Dictionary<string,bool> bools=new Dictionary<string,bool>();
        readonly Dictionary<string,string> strings=new Dictionary<string,string>();
        public ToolsScope() {
            foreach(string key in boolKeys) { present[key]=EditorPrefs.HasKey(key); bools[key]=EditorPrefs.GetBool(key); }
            foreach(string key in stringKeys) { present[key]=EditorPrefs.HasKey(key); strings[key]=EditorPrefs.GetString(key); }
        }
        public void SelectInstalled() {
            string root=Path.Combine(EditorApplication.applicationContentsPath,"PlaybackEngines/AndroidPlayer");
            if(!File.Exists(Path.Combine(root,"SDK/platforms/android-32/android.jar"))) throw new InvalidOperationException("Installed Editor SDK platform 32 is missing; no automatic SDK installation is authorized.");
            AndroidExternalToolsSettings.sdkRootPath=Path.Combine(root,"SDK");
            AndroidExternalToolsSettings.ndkRootPath=Path.Combine(root,"NDK");
            AndroidExternalToolsSettings.jdkRootPath=Path.Combine(root,"OpenJDK");
            AndroidExternalToolsSettings.gradlePath=Path.Combine(root,"Tools/gradle");
            Debug.Log("[ShareInputBuild] Scoped Android SDK="+AndroidExternalToolsSettings.sdkRootPath
                +" NDK="+AndroidExternalToolsSettings.ndkRootPath+" JDK="+AndroidExternalToolsSettings.jdkRootPath
                +" Gradle="+AndroidExternalToolsSettings.gradlePath);
        }
        public void Dispose() {
            foreach(string key in boolKeys) { if(present[key]) EditorPrefs.SetBool(key,bools[key]); else EditorPrefs.DeleteKey(key); }
            foreach(string key in stringKeys) { if(present[key]) EditorPrefs.SetString(key,strings[key]); else EditorPrefs.DeleteKey(key); }
            foreach(string key in present.Keys) if(EditorPrefs.HasKey(key)!=present[key]) throw new InvalidOperationException("External tools preference presence was not restored: "+key);
            foreach(string key in boolKeys) if(present[key] && EditorPrefs.GetBool(key)!=bools[key]) throw new InvalidOperationException("External tools preference not restored: "+key);
            foreach(string key in stringKeys) if(present[key] && EditorPrefs.GetString(key)!=strings[key]) throw new InvalidOperationException("External tools preference not restored: "+key);
            Debug.Log("[ShareInputBuild] Original external tools preferences restored and verified.");
        }
    }
    static string Hash(string path) { using(var sha=SHA256.Create()) using(var stream=File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant(); }
    [Serializable] sealed class Evidence {
        public string result,unity,buildId,buildGuid,utc,apk,package,scene,mainSha256,sceneSha256,apkSha256,metaCore,mruk,fusion,rosConnector,profileA,profileB;
        public int errors,warnings;
    }
}
#endif
