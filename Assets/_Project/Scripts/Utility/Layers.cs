using UnityEngine;

public static class Layers
{
    public static int Default = LayerMask.NameToLayer("Default");
    public static int Entity = LayerMask.NameToLayer("Entity");

    /// <summary>
    /// The Unity Terrain chunks, and only them. Terrain is classified from its splatmap by a
    /// dedicated custom pass (see SensorCustomPassSetup), which must not touch anything else -
    /// so terrain needs a layer of its own to separate it from ordinary renderers.
    /// Objects parented under a chunk (roads, buildings) deliberately stay off this layer.
    /// </summary>
    public static int Terrain = LayerMask.NameToLayer("Terrain");
}
