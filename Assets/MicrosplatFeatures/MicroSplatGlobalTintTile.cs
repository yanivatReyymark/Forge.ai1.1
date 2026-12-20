using UnityEngine;

namespace Realscape.Extraction
{
    /// <summary>
    /// Keeps the per-terrain global tint texture (the tile source imagery - satellite / drone orthophoto) assigned on the
    /// terrain's MicroSplat material instance. MicroSplatTerrain.Sync() rebuilds that instance from
    /// the shared template material, which would drop a per-terrain texture - so this component
    /// re-applies it whenever the material no longer carries it.
    /// Requires the "Global Tint (distance fade)" feature (MicroSplatGlobalTintLite) on the material.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(Terrain))]
    public class MicroSplatGlobalTintTile : MonoBehaviour
    {
        const string textureProperty = "_GlobalTintTex";

        public Texture2D tintTexture;

        Terrain terrain;

        void OnEnable()
        {
            terrain = GetComponent<Terrain>();
            Apply();
        }

        void Update()
        {
            Apply();
        }

        public void Apply()
        {
            if (terrain == null)
                terrain = GetComponent<Terrain>();

            Material material = (terrain != null) ? terrain.materialTemplate : null;
            if (material == null || tintTexture == null || !material.HasProperty(textureProperty))
                return;

            if (material.GetTexture(textureProperty) != tintTexture)
                material.SetTexture(textureProperty, tintTexture);
        }
    }
}
