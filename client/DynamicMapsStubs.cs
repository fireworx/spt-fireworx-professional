#if NO_DYNAMICMAPS
using UnityEngine;

namespace Professional;

/// <summary>SPT 5.0: DynamicMaps is not there yet, these stand-ins keep the callers as they are and do nothing.</summary>
internal static class DynamicMapsCompat
{
    internal static bool TradersChanged, TransitsChanged;

    internal static void DoorKnown(string key, Vector3 position) => KnownDoors.Known(key, position); // 5.0: the raid map of PRO draws the doors

    internal static void RingChanged() => KnownDoors.RingChanged();

    internal static void Tick()
    {
    }
}

internal static class DynamicMapsMarkers
{
    internal static void Tick()
    {
    }
}
#endif
