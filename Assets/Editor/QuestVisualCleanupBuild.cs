#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Build the current main scene to a new APK; preserve existing output and source assets.</summary>
public static class QuestVisualCleanupBuild
{
    public static void BuildAndroid()
    {
        string[] args = Environment.GetCommandLineArgs();
        int argument = Array.IndexOf(args, "-questApkOutput");
        if (argument < 0 || argument + 1 >= args.Length)
            throw new ArgumentException("Specify a new -questApkOutput path.");
        string apk = Path.GetFullPath(args[argument + 1]);
        if (File.Exists(apk)) throw new IOException("Refusing to overwrite APK: " + apk);
        Directory.CreateDirectory(Path.GetDirectoryName(apk));
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
            throw new InvalidOperationException("Android Build Support unavailable.");
        const string scene = "Assets/Scenes/main.unity";
        EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
        EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scene },
            locationPathName = apk,
            target = BuildTarget.Android,
            options = BuildOptions.Development
        });
        string evidence = JsonUtility.ToJson(new Evidence
        {
            result = report.summary.result.ToString(), apk = apk,
            buildGuid = report.summary.guid.ToString(), unity = Application.unityVersion,
            errors = report.summary.totalErrors, warnings = report.summary.totalWarnings
        }, true);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(apk), "build_result.json"), evidence);
        Debug.Log("[QuestVisualCleanupBuild] " + evidence);
        if (report.summary.result != BuildResult.Succeeded || report.summary.totalErrors != 0)
            throw new InvalidOperationException("Quest APK build failed; see build_result.json and Unity log.");
    }

    [Serializable] private sealed class Evidence
    {
        public string result, apk, buildGuid, unity;
        public int errors, warnings;
    }
}
#endif
