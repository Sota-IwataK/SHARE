#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEditor;
using UnityEngine;

public static class P103B00C3B2B3BHumanSnapshotMessageGenerator
{
    private const string SourceVariable = "SHARE_PARTICIPANT_HUMAN_SNAPSHOT_MSG";
    private const string ExpectedSha256 =
        "D28A4ED92C5AD5824EEE1DF6485F33AEE8A3346516667E685D1228A8A665E109";
    private static readonly string[] ExpectedDeclarations =
    {
        "string participant_id",
        "string writer_id",
        "string writer_session",
        "uint64 sequence",
        "string clock_domain",
        "uint64 source_timestamp_ns",
        "string frame_id",
        "string frame_session",
        "geometry_msgs/Point head_position",
        "geometry_msgs/Vector3 head_forward",
        "geometry_msgs/Point middle_proximal_position",
        "geometry_msgs/Point thumb_tip_position",
        "geometry_msgs/Point index_tip_position"
    };

    [MenuItem("SHARE/P1-03B-00C3-B2B-3B/Generate Participant Human Snapshot Message")]
    public static void Generate()
    {
        string source = Environment.GetEnvironmentVariable(SourceVariable);
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)
            || Path.GetFileName(source) != "ParticipantHumanSnapshot.msg")
            throw new FileNotFoundException("Exact-commit source required via " + SourceVariable, source);

        string hash;
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(source))
            hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
        if (!string.Equals(hash, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ParticipantHumanSnapshot.msg SHA-256 mismatch: " + hash);

        string[] declarations = File.ReadAllLines(source)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
            .ToArray();
        if (!declarations.SequenceEqual(ExpectedDeclarations, StringComparer.Ordinal))
            throw new InvalidOperationException("ParticipantHumanSnapshot.msg schema or field order mismatch");

        string outputRoot = Path.Combine(Application.dataPath, "RosMessages");
        var warnings = MessageAutoGen.GenerateSingleMessage(
            source, outputRoot, rosPackageName: "share_semantic_interfaces", verbose: true);
        for (int i = 0; i < warnings.Count; i++)
            Debug.LogWarning("[HumanSnapshot MessageGeneration] " + warnings[i]);

        string output = Path.Combine(outputRoot, "ShareSemanticInterfaces", "msg",
            "ParticipantHumanSnapshotMsg.cs");
        if (!File.Exists(output))
            throw new FileNotFoundException("Official generator did not create the C# message", output);
        VerifyGeneratedSurface(output);
        AssetDatabase.Refresh();
        Debug.Log("[HumanSnapshot] OFFICIAL_MESSAGE_GENERATION_COMPLETE source_sha256="
            + hash + " output=" + output);
    }

    private static void VerifyGeneratedSurface(string path)
    {
        string generated = File.ReadAllText(path);
        string[] fields =
        {
            "public string participant_id;",
            "public string writer_id;",
            "public string writer_session;",
            "public ulong sequence;",
            "public string clock_domain;",
            "public ulong source_timestamp_ns;",
            "public string frame_id;",
            "public string frame_session;",
            "public Geometry.PointMsg head_position;",
            "public Geometry.Vector3Msg head_forward;",
            "public Geometry.PointMsg middle_proximal_position;",
            "public Geometry.PointMsg thumb_tip_position;",
            "public Geometry.PointMsg index_tip_position;"
        };
        int previous = -1;
        for (int i = 0; i < fields.Length; i++)
        {
            int next = generated.IndexOf(fields[i], StringComparison.Ordinal);
            if (next <= previous)
                throw new InvalidOperationException("Generated field missing or out of order: " + fields[i]);
            previous = next;
        }
        if (!generated.Contains("ParticipantHumanSnapshotMsg Deserialize(")
            || !generated.Contains("void SerializeTo("))
            throw new InvalidOperationException("Official generated serialization surface missing");
    }
}
#endif
