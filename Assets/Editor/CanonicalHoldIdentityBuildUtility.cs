#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class CanonicalHoldIdentityBuildUtility
{
    public static void BuildWindowsDevelopmentPlayer()
    {
        const string scene = "Assets/Scenes/main.unity";
        string output = Path.GetFullPath("Builds/P103B00Verified/SHAREP103B00.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        EditorBuildSettingsScene[] previous = EditorBuildSettings.scenes;
        try
        {
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(scene, true) };
            EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { scene },
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.Development
            });
            Debug.Log("[P103B00] BUILD result=" + report.summary.result
                + " errors=" + report.summary.totalErrors + " output=" + output);
            EditorApplication.Exit(report.summary.result == BuildResult.Succeeded
                && report.summary.totalErrors == 0 ? 0 : 1);
        }
        finally
        {
            EditorBuildSettings.scenes = previous;
        }
    }
}
#endif
