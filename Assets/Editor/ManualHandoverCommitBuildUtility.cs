#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>Isolated development player for P1-03A two-peer commit verification.</summary>
public static class ManualHandoverCommitBuildUtility
{
    public static void BuildWindowsDevelopmentPlayer()
    {
        const string mainScene = "Assets/Scenes/main.unity";
        string output = Path.GetFullPath("Builds/P103ACommitClean/SHAREP103ACommit.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        EditorBuildSettingsScene[] previousScenes = EditorBuildSettings.scenes;
        try
        {
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(mainScene, true) };
            EditorSceneManager.OpenScene(mainScene, OpenSceneMode.Single);
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { mainScene },
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.Development
            });
            Debug.Log("[P103A-COMMIT] BUILD result=" + report.summary.result
                + " errors=" + report.summary.totalErrors + " output=" + output);
            EditorApplication.Exit(report.summary.result == BuildResult.Succeeded
                && report.summary.totalErrors == 0 ? 0 : 1);
        }
        finally
        {
            EditorBuildSettings.scenes = previousScenes;
        }
    }
}
#endif
