#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;

public static class P103B00C3BParticipantTargetIntentMessageGenerator
{
    private const string SourceEnvironmentVariable = "SHARE_PARTICIPANT_TARGET_INTENT_MSG";
    private const string ExpectedSha256 =
        "2283470630A29A4CCC2FDBBBE7CDF553ADEC87520A5B7D8E8F3FBE9F90E1BC11";
    private const long ExpectedSize = 357;
    private static readonly string[] ExpectedDeclarations =
    {
        "string participant_id",
        "string input_writer",
        "string input_session",
        "uint64 input_sequence",
        "string input_clock_domain",
        "uint64 input_timestamp_ns",
        "bool selected",
        "string source_id",
        "string session_id",
        "uint64 object_id"
    };

    [MenuItem("SHARE/P1-03B-00C3-B/Generate Participant Target Intent Message")]
    public static void Generate()
    {
        string source = Environment.GetEnvironmentVariable(SourceEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(source))
        {
            source = Path.Combine(Application.dataPath, "ROSMessageSource",
                "share_semantic_interfaces", "msg", "ParticipantTargetIntent.msg");
        }
        if (!File.Exists(source))
        {
            throw new FileNotFoundException(
                "PC-A authoritative ParticipantTargetIntent.msg must be supplied via "
                + SourceEnvironmentVariable, source);
        }
        source = Path.GetFullPath(source);
        if (!string.Equals(Path.GetFileName(source), "ParticipantTargetIntent.msg",
            StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Unexpected ROS message source filename: " + source);
        }
        if (new FileInfo(source).Length != ExpectedSize)
        {
            throw new InvalidOperationException("PC-A ParticipantTargetIntent.msg byte size mismatch.");
        }
        string hash;
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(source))
        {
            hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
        }
        if (!string.Equals(hash, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "PC-A ParticipantTargetIntent.msg SHA-256 mismatch: " + hash);
        }
        string[] declarations = File.ReadAllLines(source)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
            .ToArray();
        if (!declarations.SequenceEqual(ExpectedDeclarations, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "PC-A ParticipantTargetIntent.msg differs from the frozen 10-field schema.");
        }

        string outputRoot = Path.Combine(Application.dataPath, "RosMessages");
        var warnings = MessageAutoGen.GenerateSingleMessage(
            source, outputRoot, rosPackageName: "share_semantic_interfaces", verbose: true);
        for (int i = 0; i < warnings.Count; i++)
        {
            Debug.LogWarning("[P1-03B-00C3-B MessageGeneration] " + warnings[i]);
        }
        string generatedPath = Path.Combine(
            outputRoot, "ShareSemanticInterfaces", "msg", "ParticipantTargetIntentMsg.cs");
        if (!File.Exists(generatedPath))
        {
            throw new FileNotFoundException("Formal generator did not create expected C# class", generatedPath);
        }
        VerifyGeneratedSurface(generatedPath);
        AssetDatabase.Refresh();
        Debug.Log("[P1-03B-00C3-B] FORMAL_MESSAGE_GENERATION_COMPLETE source="
            + source + " sha256=" + hash + " output=" + generatedPath);
    }

    private static void VerifyGeneratedSurface(string path)
    {
        string generated = File.ReadAllText(path);
        string[] expectedFields =
        {
            "public string participant_id;",
            "public string input_writer;",
            "public string input_session;",
            "public ulong input_sequence;",
            "public string input_clock_domain;",
            "public ulong input_timestamp_ns;",
            "public bool selected;",
            "public string source_id;",
            "public string session_id;",
            "public ulong object_id;"
        };
        int previous = -1;
        for (int i = 0; i < expectedFields.Length; i++)
        {
            int next = generated.IndexOf(expectedFields[i], StringComparison.Ordinal);
            if (next <= previous)
            {
                throw new InvalidOperationException(
                    "Generated C# field missing or out of order: " + expectedFields[i]);
            }
            previous = next;
        }
        if (!generated.Contains("ParticipantTargetIntentMsg Deserialize(")
            || !generated.Contains("void SerializeTo(")
            || !generated.Contains("MessageRegistry.Register(k_RosMessageName, Deserialize)"))
        {
            throw new InvalidOperationException("Generated C# serializer surface is incomplete.");
        }
    }
}
#endif
