using System.IO;
using Unity.Robotics.ROSTCPConnector.MessageGeneration;
using UnityEditor;
using UnityEngine;
#if UNITY_2020_2_OR_NEWER
using UnityEditor.AssetImporters;
#else
using UnityEditor.Experimental.AssetImporters;
#endif

namespace Unity.Robotics.ROSTCPConnector.Editor.MessageGeneration
{
#if UNITY_6000_5_OR_NEWER
    [ScriptedImporter(2, "msg")]
#else
    [ScriptedImporter(1, "msg")]
#endif
    public class ScriptedMsgImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
#if UNITY_6000_5_OR_NEWER
            // Import is read-only. Use the Message Generation window for explicit C# generation.
            // Unity 6.5 prohibits nested ImportAsset, and automatic regeneration can overwrite ROS2 contracts.
            var definition = new TextAsset(File.ReadAllText(ctx.assetPath));
            ctx.AddObjectToAsset("definition", definition);
            ctx.SetMainObject(definition);
#else
            string inputPath = Path.Combine(Directory.GetCurrentDirectory(), ctx.assetPath);
            string outputPath = MessageGenBrowserSettings.Get().outputPath;
            MessageAutoGen.GenerateSingleMessage(inputPath, outputPath);

            string builtPath = MessageAutoGen.GetMessageClassPath(inputPath, outputPath);
            string builtAssetPath = Path.Combine("Assets", MessageGenBrowserSettings.ToRelativePath(builtPath));
            AssetDatabase.ImportAsset(builtAssetPath);
            Object messageClass = AssetDatabase.LoadAssetAtPath(builtAssetPath, typeof(MonoScript));
            if (messageClass != null)
                ctx.AddObjectToAsset("messageClass", messageClass);
#endif
        }
    }
}
