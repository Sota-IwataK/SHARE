using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;

public sealed class ShaderSkipVariantCompatibilityTests
{
    private static string Rewrite(string source)
    {
        Type type = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("lilToon.lilShaderContainer")).First(t => t != null);
        MethodInfo method = type.GetMethod("RemoveDuplicateSkipVariants", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        return (string)method.Invoke(null, new object[] { source });
    }

    [Test]
    public void RepeatedSubShadersKeepAllOriginalSkipKeywordsExactlyOnce()
    {
        string source = "SubShader {\r\n  #pragma skip_variants LIGHTMAP_ON DYNAMICLIGHTMAP_ON SHADOWS_SHADOWMASK\r\n}\r\n"
            + "SubShader {\r\n  #pragma skip_variants LIGHTMAP_ON DYNAMICLIGHTMAP_ON _ADDITIONAL_LIGHT_SHADOWS\r\n}\r\n";
        string result = Rewrite(source);
        foreach (string keyword in new[] { "LIGHTMAP_ON", "DYNAMICLIGHTMAP_ON", "SHADOWS_SHADOWMASK", "_ADDITIONAL_LIGHT_SHADOWS" })
            Assert.AreEqual(1, Regex.Matches(result, @"\b" + keyword + @"\b").Count, keyword);
        Assert.AreEqual(result, Rewrite(result), "Regenerating twice must not change the shader again.");
    }

    [Test]
    public void OtherShaderDirectivesAndCommentedPragmasRemainUnchanged()
    {
        string untouched = "// #pragma skip_variants KEEP_COMMENT\r\n#pragma multi_compile _ LIGHTMAP_ON\r\n"
            + "#define MATERIAL_VALUE 3\r\nfloat4 frag() { return 1; }\r\n";
        string source = untouched + "\t#pragma\tskip_variants\tLIGHTMAP_ON\t_KEYWORD_2 // first\r\n"
            + "\t#pragma skip_variants LIGHTMAP_ON _KEYWORD_2\r\n";
        string result = Rewrite(source);
        StringAssert.StartsWith(untouched, result);
        StringAssert.Contains("LIGHTMAP_ON _KEYWORD_2 // first", result);
        Assert.AreEqual(1, Regex.Matches(result, @"(?m)^\s*#pragma\s+skip_variants\b").Count);
    }
}
