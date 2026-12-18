using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Read-only startup/scene validation. Does not enter Play Mode or configure the scene.</summary>
public static class Unity65StartupValidation
{
    private const string PendingValidationKey = "SHARE.Unity65StartupValidation.Pending";

    [InitializeOnLoadMethod]
    private static void ResumePendingValidation()
    {
        if (SessionState.GetBool(PendingValidationKey, false))
            EditorApplication.update += RunWhenReady;
    }

    private static void RunWhenReady()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        EditorApplication.update -= RunWhenReady;
        SessionState.SetBool(PendingValidationKey, false);
        Run();
    }

    [Serializable]
    private sealed class AndroidSdkConfiguration
    {
        public bool previousUseEmbedded;
        public string previousSdkRoot;
        public string externalSdkRoot;
    }

    /// <summary>Explicit environment repair; never runs automatically or changes project build settings.</summary>
    public static void ConfigureAndroidSdkFromEnvironment()
    {
        string sdk = Environment.GetEnvironmentVariable("SHARE_UNITY_ANDROID_SDK");
        if (string.IsNullOrEmpty(sdk) || !File.Exists(Path.Combine(sdk, "platform-tools/adb.exe"))
            || !Directory.Exists(Path.Combine(sdk, "platforms")))
            throw new InvalidOperationException("SHARE_UNITY_ANDROID_SDK must point to an installed Android SDK.");
        var report = new AndroidSdkConfiguration
        {
            previousUseEmbedded = EditorPrefs.GetBool("SdkUseEmbedded"),
            previousSdkRoot = EditorPrefs.GetString("AndroidSdkRoot"),
            externalSdkRoot = Path.GetFullPath(sdk)
        };
        string output = Path.GetFullPath(Path.Combine(Application.dataPath, "../Logs/Unity65-android-sdk-configuration.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        File.WriteAllText(output, JsonUtility.ToJson(report, true));
        EditorPrefs.SetString("AndroidSdkRoot", report.externalSdkRoot);
        EditorPrefs.SetBool("SdkUseEmbedded", false);
        Debug.Log("[Unity65StartupValidation] Configured existing Android SDK: " + report.externalSdkRoot);
    }

    [Serializable]
    private sealed class StartupReport
    {
        public string unityVersion;
        public string projectPath;
        public string checkedAt;
        public string scene;
        public bool compiling;
        public bool updating;
        public bool playing;
        public int gameObjects;
        public int missingScripts;
        public int runners;
        public int runningRunners;
        public string[] missingScriptObjects;
        public bool passed;
    }

    [MenuItem("SHARE/Diagnostics/Validate Unity 6.5 startup")]
    public static void Run()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Startup validation requires Edit Mode.");
        if (!Application.isBatchMode && (EditorApplication.isCompiling || EditorApplication.isUpdating))
        {
            SessionState.SetBool(PendingValidationKey, true);
            EditorApplication.update -= RunWhenReady;
            EditorApplication.update += RunWhenReady;
            return;
        }
        var scene = EditorSceneManager.OpenScene("Assets/Scenes/main.unity", OpenSceneMode.Single);
        var report = new StartupReport
        {
            unityVersion = Application.unityVersion,
            projectPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..")),
            checkedAt = DateTimeOffset.Now.ToString("o"),
            scene = scene.path,
            compiling = EditorApplication.isCompiling,
            updating = EditorApplication.isUpdating,
            playing = EditorApplication.isPlaying
        };
        var missing = new List<string>();
        foreach (var root in scene.GetRootGameObjects())
        foreach (var transform in root.GetComponentsInChildren<Transform>(true))
        {
            report.gameObjects++;
            foreach (var component in transform.GetComponents<Component>())
            {
                if (component == null)
                {
                    report.missingScripts++;
                    missing.Add(Hierarchy(transform));
                    continue;
                }
                if (component.GetType().FullName != "Fusion.NetworkRunner") continue;
                report.runners++;
                if ((bool)component.GetType().GetProperty("IsRunning").GetValue(component)) report.runningRunners++;
            }
        }
        report.missingScriptObjects = missing.ToArray();
        report.passed = Application.unityVersion == "6000.5.1f1" && !report.compiling && !report.updating
            && !report.playing && report.missingScripts == 0 && report.runningRunners == 0;
        string output = Path.Combine(report.projectPath, "Logs/Unity65-startup-validation.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        File.WriteAllText(output, JsonUtility.ToJson(report, true));
        Debug.Log("[Unity65StartupValidation] passed=" + report.passed + " report=" + output);
        if (!report.passed) throw new InvalidOperationException("Startup validation failed; inspect " + output);
    }

    private static string Hierarchy(Transform value) => value.parent != null
        ? Hierarchy(value.parent) + "/" + value.name : value.name;
}
