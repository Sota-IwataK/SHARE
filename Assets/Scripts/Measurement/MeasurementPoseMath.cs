using System;
using UnityEngine;

public static class MeasurementPoseMath
{
    public static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    public static double[] Rotate(double[] p, double[] q)
    {
        if (p == null || q == null || p.Length != 3 || q.Length != 4) throw new ArgumentException("Pose dimensions invalid.");
        foreach (double v in p) if (!Finite(v)) throw new ArgumentException("Nonfinite point.");
        double norm = 0;
        foreach (double v in q) { if (!Finite(v)) throw new ArgumentException("Nonfinite rotation."); norm += v * v; }
        if (Math.Abs(norm - 1) > .002) throw new ArgumentException("Unit quaternion required.");
        double x = q[0], y = q[1], z = q[2], w = q[3];
        double u = 2 * (y * p[2] - z * p[1]), v2 = 2 * (z * p[0] - x * p[2]), t = 2 * (x * p[1] - y * p[0]);
        return new[] { p[0] + w * u + y * t - z * v2, p[1] + w * v2 + z * u - x * t, p[2] + w * t + x * v2 - y * u };
    }
    public static double[] Relative(Vector3 root, Quaternion bottleRotation, double[] localOffset, Vector3 head, Quaternion headRotation)
    {
        double[] offset = Rotate(localOffset ?? new double[3], QuaternionValues(bottleRotation));
        double[] p = { (double)root.x + offset[0] - head.x, (double)root.y + offset[1] - head.y, (double)root.z + offset[2] - head.z };
        return Rotate(p, new[] { -(double)headRotation.x, -(double)headRotation.y, -(double)headRotation.z, (double)headRotation.w });
    }
    public static double[] QuaternionValues(Quaternion q) => new[] { (double)q.x, (double)q.y, (double)q.z, (double)q.w };
    public static double Distance(double[] p) => Math.Sqrt(p[0] * p[0] + p[1] * p[1] + p[2] * p[2]);
}
