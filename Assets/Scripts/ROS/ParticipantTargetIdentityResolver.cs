using UnityEngine;

/// <summary>Reads only the Bottle selected by the caller, with no global or numeric lookup.</summary>
public static class ParticipantTargetIdentityResolver
{
    public static bool TryResolve(
        NetworkedSharedSceneObject selectedBottle,
        out CanonicalBottleIdentity identity,
        out string reason)
    {
        identity = default;
        if (selectedBottle == null || !selectedBottle.isActiveAndEnabled)
        {
            reason = "UnsupportedTarget";
            return false;
        }
        if (selectedBottle.SharedOrigin != SharedBottleOrigin.CanonicalRosObservation
            || !selectedBottle.TryGetCanonicalBottleObservation(
                out CanonicalBottleObservation observation))
        {
            reason = "CanonicalIdentityUnavailable";
            return false;
        }
        if (!observation.Valid)
        {
            reason = "CanonicalIdentityStale";
            return false;
        }
        if (!TryResolveFromSelectedGameObject(
            selectedBottle.gameObject, out CanonicalBottleObservation bound, out reason))
        {
            return false;
        }
        if (!bound.Equals(observation))
        {
            reason = "CanonicalIdentityAmbiguous";
            return false;
        }

        identity = observation.Identity;
        reason = "CanonicalIdentityVerified";
        return true;
    }

    /// <summary>Checks the binding on this exact visual object, never another object's cache.</summary>
    public static bool TryResolveFromSelectedGameObject(
        GameObject selectedVisual,
        out CanonicalBottleObservation observation,
        out string reason)
    {
        observation = default;
        if (selectedVisual == null || !selectedVisual.activeInHierarchy)
        {
            reason = "UnsupportedTarget";
            return false;
        }
        CanonicalBottleBinding binding = selectedVisual.GetComponent<CanonicalBottleBinding>();
        if (binding == null || !binding.TryGetObservation(out observation))
        {
            reason = "CanonicalBindingUnavailable";
            return false;
        }
        if (!observation.Valid)
        {
            reason = "CanonicalIdentityStale";
            return false;
        }
        if (!CanonicalBottleBinding.TryFind(
            observation.Identity, out CanonicalBottleBinding owner) || owner != binding)
        {
            reason = "CanonicalIdentityAmbiguous";
            return false;
        }
        reason = "CanonicalBindingVerified";
        return true;
    }
}
