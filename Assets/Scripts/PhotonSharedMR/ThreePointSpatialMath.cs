using System;
using UnityEngine;

/// <summary>Measurement math only. ROS handedness conversion precedes a calibrated rigid transform.</summary>
public static class ThreePointSpatialMath
{
    public static bool IsFinite(Vector3 p) => Finite(p.x) && Finite(p.y) && Finite(p.z);
    public static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);

    public static Vector3 RosAxesToUnity(Vector3 p, string convention)
    {
        if (convention == "optical") return new Vector3(p.x, -p.y, p.z);
        if (convention == "base") return new Vector3(-p.y, p.z, p.x);
        throw new ArgumentException("Explicit optical or base axis convention required.");
    }

    public static Vector3 RelativeToHead(Vector3 pointWorld, Vector3 centerEyeWorld,
        Quaternion headWorldRotation)
    {
        float norm = Mathf.Sqrt(headWorldRotation.x * headWorldRotation.x
            + headWorldRotation.y * headWorldRotation.y + headWorldRotation.z * headWorldRotation.z
            + headWorldRotation.w * headWorldRotation.w);
        if (!IsFinite(pointWorld) || !IsFinite(centerEyeWorld) || !Finite(norm)
            || Mathf.Abs(norm - 1f) > 0.001f)
            throw new ArgumentException("Finite positions and unit head quaternion required.");
        return Quaternion.Inverse(headWorldRotation) * (pointWorld - centerEyeWorld);
    }
}
