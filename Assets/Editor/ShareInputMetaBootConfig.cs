#if UNITY_EDITOR && FUSION_WEAVER && FUSION2
using System;
using Meta.XR;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.OpenXR.Features;

/// <summary>Preserve the enabled Meta feature after the disabled SpaceWarp hook, for this build only.</summary>
public sealed class ShareInputMetaBootConfig : OpenXRFeatureBuildHooks
{
    public override int callbackOrder=>1000;
    public override Type featureType=>typeof(MetaXRFeature);
    protected override void OnPreprocessBuildExt(BuildReport report) { }
    protected override void OnPostprocessBuildExt(BuildReport report) { }
    protected override void OnPostGenerateGradleAndroidProjectExt(string path) { }
    protected override void OnProcessBootConfigExt(BuildReport report,BootConfigBuilder builder)
    {
        if(ShareInputBuild.Building && report.summary.platform==BuildTarget.Android)
            builder.SetBootConfigBoolean("xr-meta-enabled",true);
    }
}
#endif
