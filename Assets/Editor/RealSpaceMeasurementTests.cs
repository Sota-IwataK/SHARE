#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

public sealed class RealSpaceMeasurementTests
{
    private static MeasurementConfiguration Config() => new MeasurementConfiguration {
        run_id="synthetic", session_id="session", position_id="static", client_id="A",
        source_id="camera", source_session_id="camera-session", object_id="bottle", measurement_point_id="point",
        data_kind="synthetic_fixture", capture_mode="LocalOperatorA"
    };
    private static string Root() => Path.Combine(Path.GetTempPath(), "share-realspace-tests", Guid.NewGuid().ToString("N"));
    private const string Calibration = "{\"schema_version\":2,\"status\":\"synthetic_fixture\"}";

    [Test] public void DefaultOffDoesNotCreateFilesOrRunner()
    {
        var owner = new GameObject("measurement-default-off");
        try {
            var logger = owner.AddComponent<RealSpaceMeasurementLogger>();
            logger.BeginRecording();
            Assert.IsFalse(logger.enableMeasurement);
            Assert.IsFalse(logger.IsRecording);
            Assert.IsNull(logger.LastDirectory);
#if FUSION_WEAVER && FUSION2
            Assert.IsNull(owner.GetComponent<Fusion.NetworkRunner>());
#endif
        } finally { UnityEngine.Object.DestroyImmediate(owner); }
    }

    [Test] public void ArchivePreservesPrecisionMissingValuesAndFrozenIdentifiers()
    {
        var config = Config();
        var archive = new MeasurementArchive(Root(), "QuestA", config, Calibration);
        config.object_id = "mutated";
        double number = 0.12345678901234567;
        archive.WriteSample(new Dictionary<string,string> {
            ["relative_x_m"] = MeasurementCsv.Number(number), ["source_stamp_ns"]="1770000000123456789",
            ["task_phase"]="Transfer", ["invalid_reason"]="comma,quote\"",
            ["object_id"]="spoofed"
        });
        archive.Finish();
        string[] lines = File.ReadAllLines(Path.Combine(archive.DirectoryPath, "operator_a.csv"));
        Assert.AreEqual(2, lines.Length);
        StringAssert.Contains("\""+MeasurementCsv.Number(number)+"\"", lines[1]);
        StringAssert.Contains("1770000000123456789", lines[1]);
        StringAssert.Contains("\"bottle\"", lines[1]);
        StringAssert.DoesNotContain("spoofed", lines[1]);
        StringAssert.Contains("\"comma,quote\"\"\"", lines[1]);
        Assert.AreEqual(number, double.Parse(MeasurementCsv.Number(number), CultureInfo.InvariantCulture));
        Assert.AreEqual(1, archive.Metadata.files[1].rows);
        Assert.AreEqual("NOT_COLLECTED_ON_THIS_CLIENT", archive.Metadata.files[0].status);
        Assert.AreEqual(Calibration, File.ReadAllText(Path.Combine(archive.DirectoryPath,"calibration.json")));
    }

    [Test] public void FinalZipHasExactlyFiveOriginalFilesAndStopIsIdempotent()
    {
        var archive = new MeasurementArchive(Root(), "QuestB", Config(), Calibration);
        archive.Finish();
        string zip = archive.ZipPath;
        archive.Finish();
        Assert.AreEqual(zip, archive.ZipPath);
        using (var input = ZipFile.OpenRead(zip)) {
            CollectionAssert.AreEquivalent(new[]{"realsense.csv","operator_a.csv","operator_b.csv","calibration.json","experiment_metadata.json"}, input.Entries.Select(e=>e.FullName));
            foreach (var entry in input.Entries)
                using (var reader = new StreamReader(entry.Open()))
                    Assert.AreEqual(File.ReadAllText(Path.Combine(archive.DirectoryPath,entry.FullName)), reader.ReadToEnd());
        }
        Assert.AreEqual("NO_SAMPLES", archive.Metadata.files[2].status);
        Assert.Throws<InvalidOperationException>(()=>archive.WriteSample(new Dictionary<string,string>()));
    }

    [Test] public void UnknownColumnsAndInvalidMetadataAreRejected()
    {
        using (var archive = new MeasurementArchive(Root(), "RealSense", Config(), Calibration))
            Assert.Throws<ArgumentException>(()=>archive.WriteSample(new Dictionary<string,string>{{"silently_drop_me","1"}}));
        Assert.Throws<ArgumentException>(()=>new MeasurementArchive(Root(),"QuestA",Config(),"{}"));
        var invalid = Config(); invalid.max_local_age_ms=double.NaN;
        Assert.Throws<ArgumentException>(()=>new MeasurementArchive(Root(),"QuestA",invalid,Calibration));
        invalid=Config(); invalid.session_id="";
        Assert.Throws<ArgumentException>(()=>new MeasurementArchive(Root(),"QuestA",invalid,Calibration));
    }

    [Test] public void RepeatedSessionsNeverReuseOutputDirectory()
    {
        string root=Root();
        using(var first = new MeasurementArchive(root,"QuestA",Config(),Calibration))
        using(var second = new MeasurementArchive(root,"QuestA",Config(),Calibration))
            Assert.AreNotEqual(first.DirectoryPath,second.DirectoryPath);
    }

    [Test] public void CalibrationBytesIncludingBomArePreservedExactly()
    {
        byte[] bytes=new System.Text.UTF8Encoding(true).GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(Calibration)).ToArray();
        using(var archive=new MeasurementArchive(Root(),"QuestA",Config(),Calibration,"",bytes))
            CollectionAssert.AreEqual(bytes,File.ReadAllBytes(Path.Combine(archive.DirectoryPath,"calibration.json")));
        Assert.Throws<ArgumentException>(()=>new MeasurementArchive(Root(),"QuestA",Config(),Calibration,"",new byte[]{1,2}));
    }

    [Test] public void HeadCoordinatesApplyLocalPointThenInverseHeadPose()
    {
        double[] p=MeasurementPoseMath.Relative(new Vector3(10,2,3), Quaternion.identity,
            new[]{0.0,0.0,1.0}, new Vector3(10,2,3), Quaternion.Euler(0,90,0));
        Assert.AreEqual(-1,p[0],1e-6); Assert.AreEqual(0,p[1],1e-6); Assert.AreEqual(0,p[2],1e-6);
        Assert.AreEqual(1,MeasurementPoseMath.Distance(p),1e-6);
    }

    [Test] public void InvalidPoseIsRejectedInsteadOfProducingMeasurement()
    {
        Assert.Throws<ArgumentException>(()=>MeasurementPoseMath.Relative(Vector3.zero,new Quaternion(0,0,0,0),null,Vector3.zero,Quaternion.identity));
        Assert.Throws<ArgumentException>(()=>MeasurementPoseMath.Relative(new Vector3(float.NaN,0,0),Quaternion.identity,null,Vector3.zero,Quaternion.identity));
        Assert.Throws<ArgumentException>(()=>MeasurementPoseMath.Relative(Vector3.zero,Quaternion.identity,new double[2],Vector3.zero,Quaternion.identity));
    }

    [TestCase(60)] [TestCase(72)] [TestCase(90)] [TestCase(120)]
    public void TenHzTargetDoesNotDriftWithRenderFrequency(int renderHz)
    {
        long deadline=0;int samples=0;
        for(int frame=0;frame<renderHz*10;frame++) {
            long now=frame*1000000000L/renderHz;
            if(now<deadline)continue;
            samples++;deadline=MeasurementCsv.NextDeadlineNs(now,deadline);
        }
        Assert.AreEqual(100,samples);
    }

    [Test] public void StalledFramesSkipExpiredDeadlinesWithoutCatchUpSamples()
    {
        long next=MeasurementCsv.NextDeadlineNs(1500000000L,100000000L);
        Assert.AreEqual(1600000000L,next);
        Assert.Greater(next,1500000000L);
    }
}
#endif
