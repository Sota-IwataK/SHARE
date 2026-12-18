#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>Editor-only acceptance evidence. Never enters Play Mode, starts ROS/Photon or executes an APK.</summary>
public sealed class RealSpaceLoggerAcceptanceTests
{
    [Serializable] private sealed class Build { public string provenance_asset; }
    [Serializable] private sealed class Provenance { public string measurement_scene; }
    [Serializable] private sealed class SceneEvidence {
        public string scope="EDITOR_SCENE_INSPECTION_ONLY", scene, scene_sha256, center_eye_path, origin_path, local_bottle_path;
        public bool logger_active, component_enabled, initial_off, calibration_assigned, provenance_assigned, hud_assigned;
        public string default_capture_mode, runtime_readiness="BLOCKED", readiness_reason="Unbound local bottle; unconfirmed Center Eye/object/point; runtime permission pending";
        public string[] button_methods;
    }
    private static string Output()
    {
        string[] args=Environment.GetCommandLineArgs();
        for(int i=0;i<args.Length-1;i++) if(args[i]=="-realSpaceAcceptanceDir")return args[i+1];
        string path=Path.Combine(Path.GetTempPath(),"share-acceptance-editor",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);return path;
    }
    private static string Hierarchy(Transform value)
    {
        if(value==null)return null;
        return value.parent==null?value.name:Hierarchy(value.parent)+"/"+value.name;
    }

    [Test] public void CandidateSceneIsOffAndHudActionsAreWired()
    {
        string output=Output();
        string buildPath=Directory.GetFiles("Builds/RealSpaceMeasurement","build_evidence.json",SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).First();
        var build=JsonUtility.FromJson<Build>(File.ReadAllText(buildPath));
        string path=JsonUtility.FromJson<Provenance>(File.ReadAllText(build.provenance_asset)).measurement_scene;
        Scene scene=SceneManager.GetSceneByPath(path);
        bool opened=!scene.IsValid() || !scene.isLoaded;
        if(opened)scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
        try {
            var loggers=scene.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<RealSpaceMeasurementLogger>(true)).ToArray();
            Assert.AreEqual(1,loggers.Length);
            var logger=loggers[0];
            var methods=new List<string>();
            foreach(var button in scene.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<Button>(true)))
                for(int i=0;i<button.onClick.GetPersistentEventCount();i++)
                    if(button.onClick.GetPersistentTarget(i)==logger)methods.Add(button.onClick.GetPersistentMethodName(i));
            var result=new SceneEvidence {scene=path,scene_sha256=MeasurementArchive.HashFile(path),
                logger_active=logger.gameObject.activeInHierarchy,component_enabled=logger.enabled,initial_off=!logger.enableMeasurement,
                center_eye_path=Hierarchy(logger.centerEye),origin_path=Hierarchy(logger.trackingOrigin),local_bottle_path=Hierarchy(logger.localBottle),
                calibration_assigned=logger.calibrationDocument!=null,provenance_assigned=logger.buildProvenance!=null,hud_assigned=logger.statusHud!=null,
                default_capture_mode=logger.configuration.capture_mode,button_methods=methods.ToArray()};
            File.WriteAllText(Path.Combine(output,"scene_inspection.json"),JsonUtility.ToJson(result,true));
            Assert.IsTrue(result.initial_off);Assert.IsTrue(result.logger_active);Assert.IsTrue(result.component_enabled);
            Assert.IsNotNull(logger.centerEye);Assert.IsTrue(result.calibration_assigned);Assert.IsTrue(result.provenance_assigned);Assert.IsTrue(result.hud_assigned);
            CollectionAssert.AreEquivalent(new[]{"ArmMeasurement","BeginRecording","EndRecording"},methods);
            Assert.IsFalse(logger.IsRecording);
        } finally { if(opened)EditorSceneManager.CloseScene(scene,true); }
    }

    [Test] public void LocalOperatorAStartSampleStopUsesActualLoggerAndExportsFiveFiles()
    {
        string output=Output(), inputs=Path.Combine(output,"synthetic_inputs_"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inputs);
        var config=new MeasurementConfiguration {run_id="acceptance-synthetic",session_id="editor-only",position_id="static-fixture",client_id="Editor-A",
            source_id="no-sensor",source_session_id="fixture",object_id="fixture-bottle",measurement_point_id="fixture-point",data_kind="synthetic_fixture",
            capture_mode="LocalOperatorA",capture_role="QuestA",calibration_path="calibration.json"};
        string configPath=Path.Combine(inputs,"measurement_config.json");
        File.WriteAllText(configPath,JsonUtility.ToJson(config,true));
        File.WriteAllText(Path.Combine(inputs,"calibration.json"),"{\"schema_version\":2,\"status\":\"synthetic_fixture\",\"measurement_point\":{\"id\":\"fixture-point\",\"verified\":false,\"mr_point_local_m\":[0,0,0]}}");
        // Use only new fixture objects, without saving/discarding an existing untitled Editor scene.
        // Invoke Sample directly in LocalOperatorA mode; no reference search, Play Mode or control components.
        var owner=new GameObject("Isolated fixture logger");var head=new GameObject("Synthetic head");var bottle=new GameObject("Synthetic bottle");
        var logger=owner.AddComponent<RealSpaceMeasurementLogger>();
        try {
            head.transform.position=new Vector3(2,1,3);bottle.transform.position=new Vector3(2.25f,.875f,4.5f);
            logger.centerEye=head.transform;logger.localBottle=bottle.transform;logger.configurationPath=configPath;
            logger.BeginRecording();Assert.IsFalse(logger.IsRecording);Assert.IsNull(logger.LastDirectory);
            logger.ArmMeasurement();Assert.IsFalse(logger.IsRecording);Assert.IsNull(logger.LastDirectory);
            logger.BeginRecording();Assert.IsTrue(logger.IsRecording);
            string first=logger.LastDirectory;logger.BeginRecording();Assert.AreEqual(first,logger.LastDirectory);
            logger.SetTaskPhaseAnnotation("SyntheticTransfer");
            var sample=typeof(RealSpaceMeasurementLogger).GetMethod("Sample",BindingFlags.NonPublic|BindingFlags.Instance);
            sample.Invoke(logger,new object[]{MeasurementCsv.MonotonicNs()});
            sample.Invoke(logger,new object[]{MeasurementCsv.MonotonicNs()});
            logger.EndRecording();Assert.IsFalse(logger.IsRecording);Assert.IsTrue(File.Exists(logger.LastZip));
            string saved=logger.LastZip;logger.EndRecording();Assert.AreEqual(saved,logger.LastZip);
            string export=Path.Combine(output,"editor_capture");Directory.CreateDirectory(export);
            foreach(string name in new[]{"realsense.csv","operator_a.csv","operator_b.csv","calibration.json","experiment_metadata.json","experiment.zip"})
                File.Copy(Path.Combine(first,name),Path.Combine(export,name),false);
            var metadata=JsonUtility.FromJson<MeasurementMetadata>(File.ReadAllText(Path.Combine(export,"experiment_metadata.json")));
            Assert.AreEqual("synthetic_fixture",metadata.data_kind);Assert.AreEqual("FINALIZED",metadata.recording_state);
            Assert.AreEqual(2,metadata.files[1].rows);Assert.AreEqual(0,metadata.files[0].rows);Assert.AreEqual(0,metadata.files[2].rows);
            string csv=File.ReadAllText(Path.Combine(export,"operator_a.csv"));
            StringAssert.Contains("NOT_USED_LOCAL_MODE",csv);StringAssert.Contains("SyntheticTransfer",csv);
            StringAssert.Contains("SOURCE_SAMPLE_TIME_UNAVAILABLE",csv);StringAssert.Contains("\"false\"",csv);
            using(var zip=ZipFile.OpenRead(saved))Assert.AreEqual(5,zip.Entries.Count);
            logger.BeginRecording();Assert.IsTrue(logger.IsRecording);Assert.AreNotEqual(first,logger.LastDirectory);Assert.IsNull(logger.LastZip);
            logger.EndRecording();
        } finally { UnityEngine.Object.DestroyImmediate(owner);UnityEngine.Object.DestroyImmediate(head);UnityEngine.Object.DestroyImmediate(bottle); }
    }

    [Test] public void MissingExplicitConfigurationRejectsStartVisibly()
    {
        var owner=new GameObject("Invalid-config fixture");
        try {
            var logger=owner.AddComponent<RealSpaceMeasurementLogger>();
            logger.configurationPath=Path.Combine(Output(),"does-not-exist-"+Guid.NewGuid().ToString("N")+".json");
            logger.ArmMeasurement();logger.BeginRecording();
            Assert.IsFalse(logger.IsRecording);Assert.IsNull(logger.LastDirectory);StringAssert.Contains("LOGGING ERROR",logger.StatusText);
        } finally { UnityEngine.Object.DestroyImmediate(owner); }
    }
}
#endif
