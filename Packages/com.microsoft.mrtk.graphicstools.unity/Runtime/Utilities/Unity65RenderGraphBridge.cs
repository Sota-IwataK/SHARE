// SHARE compatibility extension. Original Graphics Tools sources retain their MIT license.
#if GT_USE_URP && UNITY_6000_5_OR_NEWER
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Microsoft.MixedReality.GraphicsTools
{
    internal static class Unity65RenderGraphBridge
    {
        internal delegate void Commands(CommandBuffer cmd, RTHandle color, RTHandle depth, RenderTextureDescriptor descriptor);
        private sealed class PassData
        {
            internal TextureHandle Color;
            internal TextureHandle Depth;
            internal RenderTextureDescriptor Descriptor;
            internal Commands Execute;
        }

        internal static void Record(RenderGraph graph, ContextContainer frame, string name, Commands execute,
            AccessFlags colorAccess = AccessFlags.ReadWrite, bool useDepth = false)
        {
            var resources = frame.Get<UniversalResourceData>();
            using (var builder = graph.AddUnsafePass<PassData>(name, out var data))
            {
                data.Color = resources.activeColorTexture;
                data.Depth = useDepth ? resources.activeDepthTexture : default;
                data.Descriptor = frame.Get<UniversalCameraData>().cameraTargetDescriptor;
                data.Execute = execute;
                builder.UseTexture(data.Color, colorAccess);
                if (useDepth && data.Depth.IsValid()) builder.UseTexture(data.Depth, AccessFlags.ReadWrite);
                // These legacy effects deliberately publish shader globals and use temporary render targets.
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) =>
                    pass.Execute(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd),
                        pass.Color, pass.Depth, pass.Descriptor));
            }
        }
    }
}
#endif
