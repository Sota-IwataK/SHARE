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
    [ScriptedImporter(2, "action")]
#else
    [ScriptedImporter(1, "action")]
#endif
    public class ScriptedActionImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
#if UNITY_6000_5_OR_NEWER
            var definition = new TextAsset(File.ReadAllText(ctx.assetPath));
            ctx.AddObjectToAsset("definition", definition);
            ctx.SetMainObject(definition);
#else
            var inputPath = Path.Combine(Directory.GetCurrentDirectory(), ctx.assetPath);
            var outputPath = MessageGenBrowserSettings.Get().outputPath;
            ActionAutoGen.GenerateSingleAction(inputPath, MessageGenBrowserSettings.Get().outputPath);

            foreach (string builtPath in ServiceAutoGen.GetServiceClassPaths(inputPath, outputPath))
            {
                var builtAssetPath = Path.Combine("Assets", MessageGenBrowserSettings.ToRelativePath(builtPath));
                AssetDatabase.ImportAsset(builtAssetPath);
                var messageClass = AssetDatabase.LoadAssetAtPath(builtAssetPath, typeof(MonoScript));
                if (messageClass != null)
                    ctx.AddObjectToAsset("messageClass", messageClass);
            }
#endif
        }
    }
}
