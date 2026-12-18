using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Builds only a separately saved measurement scene; never cleans an existing build folder.</summary>
public static class MRAccuracyMeasurementBuild
{
    private const string AllowedScenePrefix = "Assets/Scenes/MRAccuracy/";

    [MenuItem("SHARE/MR Accuracy/Check Android Build Support")]
    public static void CheckAndroidBuildSupport()
    {
        bool supported = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);
        Debug.Log("[MRAccuracyMeasurementBuild] AndroidBuildSupport=" + supported);
        if (!supported) throw new InvalidOperationException("Android Build Support is not installed.");
    }

    [MenuItem("SHARE/MR Accuracy/Validate Selected Measurement Scene")]
    public static void ValidateSelectedScene()
    {
        Scene scene = ResolveScene();
        ValidateScene(scene);
        Debug.Log("[MRAccuracyMeasurementBuild] VALID measurementScene=" + scene.path);
    }

    [MenuItem("SHARE/MR Accuracy/Build Selected Measurement Scene for Android")]
    public static void BuildAndroidDevelopmentPlayer()
    {
        Scene scene = ResolveScene();
        string participant = ValidateScene(scene);
        CheckAndroidBuildSupport();

        EditorSceneManager.SaveScene(scene);
        string directory = Path.Combine("Builds", "MRAccuracy",
            DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string output = Path.Combine(directory, "SHARE-MR-" + participant + ".apk");
        EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scene.path },
            locationPathName = output,
            target = BuildTarget.Android,
            options = BuildOptions.Development
        });
        Debug.Log("[MRAccuracyMeasurementBuild] result=" + report.summary.result
            + " output=" + report.summary.outputPath
            + " errors=" + report.summary.totalErrors);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded
            || report.summary.totalErrors != 0)
            throw new InvalidOperationException("Measurement Android build failed; see Editor log.");
    }

    private static Scene ResolveScene()
    {
        string requested = ReadArgument("-mrMeasurementScenePath");
        if (!string.IsNullOrWhiteSpace(requested))
            return EditorSceneManager.OpenScene(requested, OpenSceneMode.Single);
        return EditorSceneManager.GetActiveScene();
    }

    private static string ValidateScene(Scene scene)
    {
        if (!scene.IsValid() || !scene.path.Replace('\\', '/').StartsWith(AllowedScenePrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Save a scene copy under " + AllowedScenePrefix + " first; main.unity is forbidden.");
        if (!File.Exists(scene.path)) throw new FileNotFoundException("Measurement scene is not saved.", scene.path);

        MRAccuracyProbeLogger staticLogger = UnityEngine.Object.FindFirstObjectByType<MRAccuracyProbeLogger>(FindObjectsInactive.Include);
        MRDynamicTraceLogger dynamicLogger = UnityEngine.Object.FindFirstObjectByType<MRDynamicTraceLogger>(FindObjectsInactive.Include);
        if (staticLogger == null || dynamicLogger == null || !staticLogger.gameObject.activeInHierarchy
            || !dynamicLogger.gameObject.activeInHierarchy || !staticLogger.enabled || !dynamicLogger.enabled)
            throw new InvalidOperationException("Both active read-only loggers must be in the measurement scene.");

        SerializedObject staticData = new SerializedObject(staticLogger);
        SerializedObject dynamicData = new SerializedObject(dynamicLogger);
        Transform tip = staticData.FindProperty("observedProbeTip").objectReferenceValue as Transform;
        string run = staticData.FindProperty("runId").stringValue;
        string participant = staticData.FindProperty("participantId").stringValue;
        string calibration = staticData.FindProperty("calibrationSession").stringValue;
        if (tip == null || string.IsNullOrWhiteSpace(run) || string.IsNullOrWhiteSpace(calibration)
            || (participant != "QuestA" && participant != "QuestB"))
            throw new InvalidOperationException("Set the tracked probe tip and static run/participant/calibration IDs.");
        SerializedProperty pointIds = staticData.FindProperty("pointIds");
        if (pointIds == null || pointIds.arraySize < 4
            || pointIds.GetArrayElementAtIndex(0).stringValue != "R0"
            || pointIds.GetArrayElementAtIndex(1).stringValue != "RX"
            || pointIds.GetArrayElementAtIndex(2).stringValue != "RZ"
            || !pointIds.GetArrayElementAtIndex(3).stringValue.StartsWith("E", StringComparison.Ordinal)
            || staticData.FindProperty("samplesPerPoint").intValue < 5)
            throw new InvalidOperationException("Use R0,RX,RZ then evaluation E points, with at least five touches each.");
        if (dynamicData.FindProperty("runId").stringValue != run
            || dynamicData.FindProperty("participantId").stringValue != participant
            || dynamicData.FindProperty("calibrationSession").stringValue != calibration)
            throw new InvalidOperationException("Static and dynamic logger identifiers differ.");
        if (UnityEngine.Object.FindFirstObjectByType<PhotonFusionSharedRoomBootstrap>(FindObjectsInactive.Include) == null)
            throw new InvalidOperationException("Photon bootstrap is missing.");
        return participant;
    }

    private static string ReadArgument(string key)
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }
}
