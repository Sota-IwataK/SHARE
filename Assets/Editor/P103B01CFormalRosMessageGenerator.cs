#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;

public static class P103B01CFormalRosMessageGenerator
{
    private const string Source = @"C:\Users\23044\shear_ws_ros_lf\src\share_semantic_interfaces\msg\LocalHoldState.msg";
    private const string ExpectedSha256 = "AFA981C9D16FBE845982EC22C24D88A5B04F7CD9EB813FFE67099EE6265BCE55";

    [MenuItem("SHARE/P1-03B-01C/Generate Formal LocalHoldState Message")]
    public static void Generate()
    {
        if (!File.Exists(Source)) throw new FileNotFoundException("Formal ROS schema missing", Source);
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (var stream = File.OpenRead(Source))
        {
            string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
            if (!string.Equals(actual, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Formal ROS schema SHA256 mismatch: " + actual);
        }

        string outputRoot = Path.Combine(Application.dataPath, "RosMessages");
        var warnings = MessageAutoGen.GenerateSingleMessage(Source, outputRoot, verbose: true);
        for (int i = 0; i < warnings.Count; i++) Debug.LogWarning("[P1-03B-01C MessageGeneration] " + warnings[i]);
        AssetDatabase.Refresh();
        Debug.Log("[P1-03B-01C] FORMAL_MESSAGE_GENERATION_COMPLETE output="
            + MessageAutoGen.GetMessageClassPath(Source, outputRoot));
    }
}
#endif
