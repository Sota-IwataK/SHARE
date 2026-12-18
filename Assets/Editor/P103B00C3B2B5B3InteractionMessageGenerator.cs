#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEditor;
using UnityEngine;

public static class P103B00C3B2B5B3InteractionMessageGenerator
{
    private const string ExpectedSha256 =
        "5190B4B4F63D14953287702A9473D128DFD363A944DB715183CE3F9554727603";

    private static readonly string[] ExpectedDeclarations =
    {
        "uint8 UNKNOWN=0",
        "uint8 FALSE=1",
        "uint8 TRUE=2",
        "uint8 SOURCE_MRTK_SELECTION=1",
        "string participant_id",
        "string writer_id",
        "string writer_session",
        "uint64 sequence",
        "string clock_domain",
        "uint64 source_timestamp_ns",
        "string source_id",
        "string session_id",
        "uint64 object_id",
        "uint8 interaction_state",
        "uint8 source_type"
    };

    [MenuItem("SHARE/P1-03B-00C3-B2B-5B3/Generate Bottle Interaction Evidence Message")]
    public static void Generate()
    {
        string source = Path.Combine(Application.dataPath, "ROSMessageSource",
            "share_semantic_interfaces", "msg", "ParticipantBottleInteractionEvidence.msg");
        if (!File.Exists(source))
            throw new FileNotFoundException("Exact PC-A message source is required", source);

        string hash;
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(source))
            hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
        if (!string.Equals(hash, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Interaction message SHA-256 mismatch: " + hash);

        string[] declarations = File.ReadAllLines(source)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
            .ToArray();
        if (!declarations.SequenceEqual(ExpectedDeclarations, StringComparer.Ordinal))
            throw new InvalidOperationException("Interaction message schema differs from PC-A exact commit");

        string outputRoot = Path.Combine(Application.dataPath, "RosMessages");
        var warnings = MessageAutoGen.GenerateSingleMessage(source, outputRoot,
            rosPackageName: "share_semantic_interfaces", verbose: true);
        for (int i = 0; i < warnings.Count; i++)
            Debug.LogWarning("[Interaction MessageGeneration] " + warnings[i]);

        string output = Path.Combine(outputRoot, "ShareSemanticInterfaces", "msg",
            "ParticipantBottleInteractionEvidenceMsg.cs");
        if (!File.Exists(output))
            throw new FileNotFoundException("Official generator did not create the message", output);
        VerifyGeneratedSurface(output);
        AssetDatabase.Refresh();
        Debug.Log("[Interaction] OFFICIAL_MESSAGE_GENERATION_COMPLETE source_sha256="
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
            "public string source_id;",
            "public string session_id;",
            "public ulong object_id;",
            "public byte interaction_state;",
            "public byte source_type;"
        };
        int previous = -1;
        for (int i = 0; i < fields.Length; i++)
        {
            int next = generated.IndexOf(fields[i], StringComparison.Ordinal);
            if (next <= previous)
                throw new InvalidOperationException("Generated field missing or out of order: " + fields[i]);
            previous = next;
        }
        if (!generated.Contains("ParticipantBottleInteractionEvidenceMsg Deserialize(")
            || !generated.Contains("void SerializeTo(")
            || !generated.Contains("MessageRegistry.Register(k_RosMessageName, Deserialize)"))
            throw new InvalidOperationException("Official generated serializer surface missing");
    }
}
#endif
