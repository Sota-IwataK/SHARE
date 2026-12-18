using System;
using UnityEngine;

/// <summary>Validation shared by the Fusion record and the local Meta adapter.</summary>
public static class ColocationProtocol
{
    public static bool IsValidPayload(int epoch, string group, string anchor, Vector3 position, Quaternion rotation)
    {
        return epoch > 0 && Guid.TryParse(group, out Guid g) && g != Guid.Empty
            && Guid.TryParse(anchor, out Guid a) && a != Guid.Empty
            && Finite(position.x) && Finite(position.y) && Finite(position.z)
            && Finite(rotation.x) && Finite(rotation.y) && Finite(rotation.z) && Finite(rotation.w)
            && Mathf.Abs(Quaternion.Dot(rotation, rotation) - 1f) < 0.01f;
    }

    public static bool MatchesAttempt(int capturedGeneration, int currentGeneration,
        int capturedEpoch, int currentEpoch, bool connected)
    {
        return connected && capturedGeneration == currentGeneration && capturedEpoch > 0
            && capturedEpoch == currentEpoch;
    }

    private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
