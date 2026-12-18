using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class RelationPhase01RuntimeBuildUtility
{
    private const string OutputArgument = "-relationProbeBuildPath";

    public static void BuildDevelopmentPlayer()
    {
        string output = GetArgument(Environment.GetCommandLineArgs(), OutputArgument);
        if (string.IsNullOrWhiteSpace(output))
            throw new ArgumentException(OutputArgument + " is required.");

        string fullOutput = Path.GetFullPath(output);
        string directory = Path.GetDirectoryName(fullOutput);
        if (string.IsNullOrEmpty(directory)) throw new IOException("Invalid build output: " + fullOutput);
        Directory.CreateDirectory(directory);

        const string mainScene = "Assets/Scenes/main.unity";
        EditorBuildSettingsScene[] originalScenes = EditorBuildSettings.scenes;
        EditorSceneManager.OpenScene(mainScene, OpenSceneMode.Single);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(mainScene, true) };
        BuildReport report;
        try
        {
            report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { mainScene },
                locationPathName = fullOutput,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.Development
            });
        }
        finally
        {
            EditorBuildSettings.scenes = originalScenes;
        }
        BuildSummary summary = report.summary;
        Debug.Log("[RelationPhase01Build] result=" + summary.result
            + " errors=" + summary.totalErrors + " warnings=" + summary.totalWarnings
            + " output=" + summary.outputPath);
        EditorApplication.Exit(summary.result == BuildResult.Succeeded && summary.totalErrors == 0 ? 0 : 1);
    }

    private static string GetArgument(string[] args, string key)
    {
        string prefix = key + "=";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return args[i].Substring(prefix.Length);
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return args[i + 1];
        }
        return null;
    }
}
