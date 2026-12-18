#if UNITY_EDITOR
using NUnit.Framework;
using UnityEngine;

public sealed class ThreePointSpatialMathTests
{
    [Test] public void OpticalAndBaseAxesAreExplicit()
    {
        Assert.AreEqual(new Vector3(1, -2, 3),
            ThreePointSpatialMath.RosAxesToUnity(new Vector3(1, 2, 3), "optical"));
        Assert.AreEqual(new Vector3(-2, 3, 1),
            ThreePointSpatialMath.RosAxesToUnity(new Vector3(1, 2, 3), "base"));
        Assert.Throws<System.ArgumentException>(() =>
            ThreePointSpatialMath.RosAxesToUnity(Vector3.one, "unknown"));
    }

    [Test] public void HeadTranslationAndRotationAreRemovedInThatOrder()
    {
        Quaternion rotation = Quaternion.Euler(0, 90, 0);
        Vector3 head = new Vector3(10, 2, -3);
        Vector3 bottle = head + rotation * new Vector3(.2f, -.1f, 1.5f);
        Assert.Less(Vector3.Distance(new Vector3(.2f, -.1f, 1.5f),
            ThreePointSpatialMath.RelativeToHead(bottle, head, rotation)), .00001f);
    }

    [Test] public void InvalidQuaternionCannotProduceAnErrorMeasurement()
    {
        Assert.Throws<System.ArgumentException>(() => ThreePointSpatialMath.RelativeToHead(
            Vector3.one, Vector3.zero, new Quaternion(0, 0, 0, 0)));
    }

    [Test] public void DefaultOffLoggerCannotOpenAFileOrStartARunner()
    {
        var owner = new GameObject("spatial-default-off-test");
        try
        {
            ThreePointSpatialLogger logger = owner.AddComponent<ThreePointSpatialLogger>();
            logger.BeginMeasurement();
            Assert.IsFalse(logger.enableMeasurement);
            Assert.IsNull(logger.OutputPath);
#if FUSION_WEAVER && FUSION2
            Assert.IsNull(owner.GetComponent<Fusion.NetworkRunner>());
#endif
        }
        finally { Object.DestroyImmediate(owner); }
    }
}
#endif
