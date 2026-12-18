using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

public sealed class Unity65CompatibilityTests
{
    [Test]
    public void LegacyLocalHandlesRemainDistinctAndDoNotBecomeCanonicalIdentity()
    {
        var first = new GameObject("LocalIdentityA");
        var second = new GameObject("LocalIdentityB");
        try
        {
            int firstId = UnityObjectIdentity.LocalId(first);
            Assert.AreNotEqual(0, firstId);
            Assert.AreNotEqual(firstId, UnityObjectIdentity.LocalId(second));
            Assert.AreEqual(firstId, UnityObjectIdentity.LocalId(first));
            Assert.AreNotEqual(UnityObjectIdentity.DiagnosticId(first), UnityObjectIdentity.DiagnosticId(second));
            Assert.AreEqual(0, UnityObjectIdentity.LocalId(null));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(first);
            UnityEngine.Object.DestroyImmediate(second);
        }
    }

    [Test]
    public void XriDebuggerRowsKeepObjectIdentityWithoutConvertingEntityIdsToInt()
    {
        Type debugger = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType("UnityEditor.XR.Interaction.Toolkit.XRInteractionDebuggerWindow"))
            .FirstOrDefault(type => type != null);
        Assert.NotNull(debugger, "The compatible XRI debugger assembly must be loaded.");
        MethodInfo allocate = debugger.GetMethod("GetUniqueTreeViewId", BindingFlags.Static | BindingFlags.NonPublic);
        MethodInfo resolve = debugger.GetMethod("GetTreeViewObject", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(allocate);
        Assert.NotNull(resolve);
        var first = new GameObject("XriTreeIdentityA");
        var second = new GameObject("XriTreeIdentityB");
        try
        {
            int firstRow = (int)allocate.Invoke(null, new object[] { first });
            int secondRow = (int)allocate.Invoke(null, new object[] { second });
            Assert.AreNotEqual(firstRow, secondRow);
            Assert.AreEqual(firstRow, (int)allocate.Invoke(null, new object[] { first }));
            Assert.AreSame(first, resolve.Invoke(null, new object[] { firstRow }));
            Assert.AreSame(second, resolve.Invoke(null, new object[] { secondRow }));
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(first);
            UnityEngine.Object.DestroyImmediate(second);
        }
    }
}
