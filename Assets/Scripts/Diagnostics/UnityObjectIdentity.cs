using System.Collections.Generic;
using UnityEngine;

/// <summary>Local diagnostic handles, never canonical bottle IDs or Photon ownership IDs.</summary>
public static class UnityObjectIdentity
{
#if UNITY_6000_3_OR_NEWER
    private static readonly Dictionary<EntityId, int> localHandles = new Dictionary<EntityId, int>();
    private static int nextHandle = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset()
    {
        localHandles.Clear();
        nextHandle = -1;
    }
#endif

    public static int LocalId(Object value)
    {
        if (value == null) return 0;
#if UNITY_6000_3_OR_NEWER
        EntityId identity = value.GetEntityId();
        if (!localHandles.TryGetValue(identity, out int handle))
        {
            handle = nextHandle;
            nextHandle = checked(nextHandle - 1);
            localHandles.Add(identity, handle);
        }
        return handle;
#else
        return value.GetInstanceID();
#endif
    }

    public static string DiagnosticId(Object value)
    {
        if (value == null) return "0";
#if UNITY_6000_3_OR_NEWER
        return value.GetEntityId().ToString();
#else
        return value.GetInstanceID().ToString();
#endif
    }
}
