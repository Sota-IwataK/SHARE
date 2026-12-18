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
    [ScriptedImporter(2, "srv")]
#else
    [ScriptedImporter(1, "srv")]
#endif
    public class ScriptedSrvImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
#if UNITY_6000_5_OR_NEWER
            var definition = new TextAsset(File.ReadAllText(ctx.assetPath));
            ctx.AddObjectToAsset("definition", definition);
            ctx.SetMainObject(definition);
#else
            string inputPath = Path.Combine(Directory.GetCurrentDirectory(), ctx.assetPath);
            string outputPath = MessageGenBrowserSettings.Get().outputPath;
            ServiceAutoGen.GenerateSingleService(inputPath, MessageGenBrowserSettings.Get().outputPath);

            foreach (string builtPath in ServiceAutoGen.GetServiceClassPaths(inputPath, outputPath))
            {
                string builtAssetPath = Path.Combine("Assets", MessageGenBrowserSettings.ToRelativePath(builtPath));
                AssetDatabase.ImportAsset(builtAssetPath);
                Object messageClass = AssetDatabase.LoadAssetAtPath(builtAssetPath, typeof(MonoScript));
                if (messageClass != null)
                    ctx.AddObjectToAsset("messageClass", messageClass);
            }
#endif
        }
    }
}
