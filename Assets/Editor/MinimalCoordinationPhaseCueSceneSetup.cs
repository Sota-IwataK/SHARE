using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class MinimalCoordinationPhaseCueSceneSetup
{
    private const string ScenePath = "Assets/Scenes/main.unity";
    private const string RootName = "PhotonSharedMR";
    private const string StateName = "SharedTeamStateSceneObject";
    private const string CueName = "CoordinationPhaseIndicator";

    [MenuItem("SHARE/Paper 1/Ensure Minimal Coordination Phase Cue")]
    public static void Configure()
    {
        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject root = GameObject.Find(RootName);
        GameObject stateObject = GameObject.Find(StateName);
        if (root == null || stateObject == null)
            throw new InvalidOperationException("Required Shared scene objects are missing.");

        SharedTeamControlStateNetwork source = stateObject.GetComponent<SharedTeamControlStateNetwork>();
        if (source == null) throw new InvalidOperationException("Shared control state source is missing.");

        Transform existing = root.transform.Find(CueName);
        GameObject indicator = existing != null ? existing.gameObject : new GameObject(CueName);
        indicator.transform.SetParent(root.transform, false);
        indicator.SetActive(true);

        TextMesh text = indicator.GetComponent<TextMesh>();
        if (text == null) text = indicator.AddComponent<TextMesh>();
        text.text = "Unavailable";
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.characterSize = 0.012f;
        text.fontSize = 48;
        text.color = Color.white;

        MinimalCoordinationPhaseCue cue = indicator.GetComponent<MinimalCoordinationPhaseCue>();
        if (cue == null) cue = indicator.AddComponent<MinimalCoordinationPhaseCue>();
        cue.SetReferences(source, text);

        EditorUtility.SetDirty(root);
        EditorUtility.SetDirty(indicator);
        EditorUtility.SetDirty(text);
        EditorUtility.SetDirty(cue);
        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save " + ScenePath);
        AssetDatabase.SaveAssets();
        VerifyLoadedScene(root, source);
        Debug.Log("[P1-MR-CUE] scene configured and verified: " + ScenePath);
    }

    public static void ConfigureForBatch()
    {
        try
        {
            Configure();
            EditorApplication.Exit(0);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            EditorApplication.Exit(1);
        }
    }

    public static void VerifyForBatch()
    {
        try
        {
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            GameObject root = GameObject.Find(RootName);
            GameObject stateObject = GameObject.Find(StateName);
            VerifyLoadedScene(root, stateObject != null ? stateObject.GetComponent<SharedTeamControlStateNetwork>() : null);
            Debug.Log("[P1-MR-CUE] saved scene references verified");
            EditorApplication.Exit(0);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            EditorApplication.Exit(1);
        }
    }

    private static void VerifyLoadedScene(GameObject root, SharedTeamControlStateNetwork source)
    {
        if (root == null || source == null) throw new InvalidOperationException("Root or source missing.");
        Transform child = root.transform.Find(CueName);
        if (child == null || !child.gameObject.activeSelf) throw new InvalidOperationException("Phase indicator missing or inactive.");
        MinimalCoordinationPhaseCue cue = child.GetComponent<MinimalCoordinationPhaseCue>();
        TextMesh text = child.GetComponent<TextMesh>();
        if (cue == null || text == null) throw new InvalidOperationException("Phase cue or TextMesh missing.");
        SerializedObject serialized = new SerializedObject(cue);
        if (serialized.FindProperty("stateSource").objectReferenceValue != source
            || serialized.FindProperty("phaseText").objectReferenceValue != text)
            throw new InvalidOperationException("Phase cue serialized references do not resolve.");
        if (child.GetComponentInParent<RoleBasedInfoFilter>() != null)
            throw new InvalidOperationException("Phase cue must be independent of role visibility.");
    }

    public static void BuildAndroidDevelopmentPlayer()
    {
        const string key = "-minimalCueBuildPath";
        string[] args = Environment.GetCommandLineArgs();
        string output = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
                output = args[i].Substring(key.Length + 1);
            else if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                output = args[++i];
        }
        if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException(key + " is required.");
        string fullOutput = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutput));
        if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android))
            throw new InvalidOperationException("Could not switch to Android build target.");
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = fullOutput,
            target = BuildTarget.Android,
            options = BuildOptions.Development
        });
        BuildSummary summary = report.summary;
        Debug.Log("[P1-MR-CUE] Android build result=" + summary.result
            + " errors=" + summary.totalErrors + " warnings=" + summary.totalWarnings
            + " output=" + summary.outputPath + " size=" + summary.totalSize);
        EditorApplication.Exit(summary.result == BuildResult.Succeeded && summary.totalErrors == 0 ? 0 : 1);
    }
}
