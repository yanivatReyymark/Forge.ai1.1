using UnityEngine;

/// <summary>
/// Which way the road runs at a given point, at runtime.
///
/// This is the driving-time counterpart of the road detection in
/// <c>Editor/EnvironmentPreparer.cs</c>, and it is deliberately a separate, smaller thing rather
/// than a shared helper: the editor tool *searches a whole map* for somewhere to start, so it needs
/// seeds, a grid, clearance tests and scoring. Here the point is already chosen - all that is left
/// is "which way does the road face here". Sharing one class would have meant dragging the search
/// machinery into the runtime build for no benefit.
///
/// The evidence it can use is the same, and just as uneven across the four environments, so every
/// layer is optional and the caller is told when none of them applied:
///
///   Givat Nili      road-named materials ('Road_MAT')
///   Givat Nili 2.0  road-named materials AND a splatmap whose layers 0/1 are asphalt/dirt road
///   Taiwan          a 'RoadSystem' hierarchy, no road-named materials
///   Isfiya          none of the above
/// </summary>
public static class RoadHeading
{
    private static readonly string[] MaterialWords =
        { "road", "asphalt", "highway", "street", "pavement", "paved", "tarmac" };

    // 'Track' is excluded on purpose: in all four scenes the Track(n) roots are terrain chunk
    // groups, not roads, and matching them would call the entire map a road.
    private static readonly string[] HierarchyWords = { "road", "highway", "street" };

    private const float MinRoadWeight = 0.5f;

    /// <summary>
    /// The heading of the road under <paramref name="hit"/>, or false when this spot gives no road
    /// evidence at all - in which case the caller should keep whatever heading it already had,
    /// rather than snapping the vehicle to an arbitrary direction.
    /// </summary>
    public static bool TryResolve(RaycastHit hit, out Vector3 forward, out string evidence)
    {
        forward = Vector3.forward;
        evidence = null;

        var renderer = hit.collider != null ? hit.collider.GetComponent<Renderer>() : null;
        if (renderer != null)
        {
            if (HasRoadMaterial(renderer))
            {
                forward = LongAxis(renderer);
                evidence = "road material";
                return true;
            }

            if (UnderRoadHierarchy(renderer.transform))
            {
                forward = LongAxis(renderer);
                evidence = "road hierarchy";
                return true;
            }
        }

        if (hit.collider is TerrainCollider terrainCollider)
        {
            var terrain = terrainCollider.GetComponent<Terrain>();
            if (terrain != null && TrySplatDirection(terrain, hit.point, out forward, out float weight))
            {
                evidence = $"road splat {weight:F2}";
                return true;
            }
        }

        return false;
    }

    private static bool HasRoadMaterial(Renderer renderer)
    {
        foreach (var material in renderer.sharedMaterials)
            if (material != null && Matches(material.name, MaterialWords)) return true;
        return false;
    }

    private static bool UnderRoadHierarchy(Transform transform)
    {
        for (var t = transform; t != null; t = t.parent)
            if (Matches(t.name, HierarchyWords)) return true;
        return false;
    }

    private static bool Matches(string name, string[] words)
    {
        if (string.IsNullOrEmpty(name)) return false;
        string lower = name.ToLowerInvariant();
        foreach (var word in words) if (lower.Contains(word)) return true;
        return false;
    }

    /// <summary>
    /// A road segment is authored long on one of its own local axes. Taken from the mesh's local
    /// bounds rather than the renderer's world bounds, because the world AABB of a segment running
    /// diagonally is square and says nothing about which way it points.
    /// </summary>
    private static Vector3 LongAxis(Renderer renderer)
    {
        var filter = renderer.GetComponent<MeshFilter>();
        if (filter == null || filter.sharedMesh == null) return renderer.transform.forward;

        var size = filter.sharedMesh.bounds.size;
        var local = size.x >= size.z ? Vector3.right : Vector3.forward;

        var world = renderer.transform.TransformDirection(local);
        world.y = 0f;
        return world.sqrMagnitude < 1e-4f ? Vector3.forward : world.normalized;
    }

    /// <summary>
    /// For painted roads: the direction in which the splatmap stays road furthest. Eight headings
    /// sampled both ways, which covers the full circle because each one is tested in both
    /// directions.
    /// </summary>
    private static bool TrySplatDirection(Terrain terrain, Vector3 point, out Vector3 forward, out float weight)
    {
        forward = Vector3.forward;
        weight = WeightAt(terrain, point);
        if (weight < MinRoadWeight) return false;

        float best = -1f;
        for (int a = 0; a < 8; a++)
        {
            float radians = a * Mathf.PI / 8f;
            var direction = new Vector3(Mathf.Cos(radians), 0f, Mathf.Sin(radians));

            float score = WeightAt(terrain, point + direction * 8f)
                        + WeightAt(terrain, point + direction * 16f)
                        + WeightAt(terrain, point - direction * 8f)
                        + WeightAt(terrain, point - direction * 16f);

            if (score > best) { best = score; forward = direction; }
        }

        return true;
    }

    private static float WeightAt(Terrain terrain, Vector3 world)
    {
        var data = terrain.terrainData;
        if (data == null) return 0f;

        Vector3 local = world - terrain.transform.position;
        float nx = local.x / data.size.x, nz = local.z / data.size.z;
        if (nx < 0f || nx > 1f || nz < 0f || nz > 1f) return 0f;

        int ax = Mathf.Clamp(Mathf.RoundToInt(nx * (data.alphamapWidth - 1)), 0, data.alphamapWidth - 1);
        int az = Mathf.Clamp(Mathf.RoundToInt(nz * (data.alphamapHeight - 1)), 0, data.alphamapHeight - 1);

        float[,,] cell = data.GetAlphamaps(ax, az, 1, 1);
        var layers = data.terrainLayers;

        float best = 0f;
        for (int i = 0; i < layers.Length && i < cell.GetLength(2); i++)
        {
            if (layers[i] == null) continue;
            string name = layers[i].name.ToLowerInvariant();

            // Asphalt is checked first: '02_DirtUnpavedRoad' contains both words.
            float bias = name.Contains("asphalt") || name.Contains("pavedroad") || name.Contains("highway") ? 1f
                       : name.Contains("dirt") || name.Contains("unpaved") ? 0.7f
                       : name.Contains("road") ? 0.85f
                       : 0f;

            if (bias > 0f) best = Mathf.Max(best, cell[0, 0, i] * bias);
        }

        return best;
    }
}
